using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using OpenIddict.Abstractions;
using static NewDay.Host.Tests.Identity.IdentityGivens;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Security review of PR #261 (identity stream): tenant isolation of identity records (M2), the grant ceiling
/// (minor 7) and the identity handlers' share of both. No database.
/// </summary>
public sealed class IdentityReviewTests
{
    private static readonly CommandContext OtherTenant = Tenant with { Tenant = new TenantId(new Guid("00000000-0000-4000-8000-0000000000e2")) };

    private static readonly Guid Admin = new("00000000-0000-4000-8000-00000000ad01");

    private static CommandContext As(Guid person, CommandContext? tenant = null) =>
        (tenant ?? Tenant) with { Actor = new Actor(person.ToString("D"), ActorKind.Person) };

    private static InMemoryKernel DevWithMari()
    {
        var kernel = new InMemoryKernel(new IdentityModule());
        foreach (var command in RolesAndSets().Append(InviteMari()).Append(AcceptMari()))
        {
            Assert.True(kernel.Execute(Tenant, CommandPlan.Of(command)).Succeeded, command.GetType().Name);
        }

        return kernel;
    }

    // ---- M2: another tenant cannot touch this tenant's identity records ---------------------------------------

    [Fact]
    public void An_admin_of_another_tenant_cannot_assign_a_role_to_or_revoke_a_person_of_this_tenant()
    {
        var kernel = DevWithMari();
        var before = KernelJson.Canonical(kernel.State<MembershipState>(IdentityStreams.Membership(P)));
        var versions = kernel.RecordVersions.Count(v => v.Record == IdentityStreams.Membership(P));

        var assign = kernel.Execute(OtherTenant, CommandPlan.Of(new AssignRole(NewId(), P, "Admin")));
        var remove = kernel.Execute(OtherTenant, CommandPlan.Of(new RemoveRole(NewId(), P, "Accountant")));
        var revoke = kernel.Execute(OtherTenant, CommandPlan.Of(new RevokeMembership(NewId(), P)));

        Assert.All([assign, remove, revoke], r => Assert.Contains(r.Errors, e => e.Code == IdentityErrors.NotAMember));
        Assert.Equal(before, KernelJson.Canonical(kernel.State<MembershipState>(IdentityStreams.Membership(P))));
        Assert.Equal(versions, kernel.RecordVersions.Count(v => v.Record == IdentityStreams.Membership(P)));
    }

    [Fact]
    public void Another_tenant_neither_redefines_this_tenants_roles_and_sets_nor_cancels_or_accepts_its_invitations()
    {
        var kernel = DevWithMari();
        var j = NewId();
        Assert.True(kernel.Execute(Tenant, CommandPlan.Of(InviteMari(invitation: j, email: "jaan@example.com"))).Succeeded);

        Assert.True(kernel.Execute(OtherTenant, CommandPlan.Of(new DefinePermissionSet(NewId(), "Theirs", ["*"]))).Succeeded);
        var role = kernel.Execute(OtherTenant, CommandPlan.Of(new DefineRole(NewId(), "Accountant", ["Theirs"])));
        var set = kernel.Execute(OtherTenant, CommandPlan.Of(new DefinePermissionSet(NewId(), "Bookkeeping", ["*"])));
        var cancel = kernel.Execute(OtherTenant, CommandPlan.Of(new CancelInvitation(NewId(), j)));
        var accept = kernel.Execute(OtherTenant, CommandPlan.Of(AcceptMari(invitation: j, person: Q, email: "jaan@example.com", identity: new LinkedIdentity(EntraIssuer, "jaan"))));

        Assert.Contains(role.Errors, e => e.Code == IdentityErrors.NameTaken);
        Assert.Contains(set.Errors, e => e.Code == IdentityErrors.NameTaken);
        Assert.Contains(cancel.Errors, e => e.Code == IdentityErrors.InvitationNotFound);
        Assert.Contains(accept.Errors, e => e.Code == IdentityErrors.InvitationNotFound);
        Assert.Equal(KernelJson.Canonical(new RoleState("Accountant", ["Bookkeeping"])), KernelJson.Canonical(kernel.State<RoleState>(IdentityStreams.Role("Accountant"))));
        Assert.Equal(InvitationStatus.Pending, kernel.State<InvitationState>(IdentityStreams.Invitation(j))?.Status);
    }

    [Fact]
    public void Another_tenant_cannot_invite_with_this_tenants_roles()
    {
        var kernel = DevWithMari();

        var invite = kernel.Execute(OtherTenant, CommandPlan.Of(InviteMari(invitation: NewId(), email: "x@example.com")));

        Assert.Contains(invite.Errors, e => e.Code == IdentityErrors.UnknownRole && e.Field == "roles[0].role");
    }

    // ---- Minor 7: nobody grants more than they hold ----------------------------------------------------------

    /// <summary>Mari (P) is Accountant for C1; Admin (person <see cref="Admin"/>) has Admin for every company.</summary>
    private static InMemoryKernel WithAdminAndAccountant()
    {
        var kernel = DevWithMari();
        var invitation = NewId();
        foreach (var command in new Command[]
        {
            InviteMari(invitation: invitation, email: "admin@example.com", roles: [new RoleGrant("Admin")]),
            AcceptMari(invitation: invitation, person: Admin, email: "admin@example.com", identity: new LinkedIdentity(EntraIssuer, "admin")),
        })
        {
            Assert.True(kernel.Execute(Tenant, CommandPlan.Of(command)).Succeeded, command.GetType().Name);
        }

        return kernel;
    }

    private static ExecutionResult Run(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var plan = CommandPlan.Of(command);
        Assert.Equal(kernel.Simulate(context, plan).Succeeded, kernel.Execute(context, plan) is var executed && executed.Succeeded);
        return executed;
    }

    private static void Refused(ExecutionResult result, string field) =>
        Assert.True(result.Errors.Any(e => e.Code == IdentityErrors.GrantExceedsOwn && e.Field == field), KernelJson.Canonical(result.Errors));

    [Fact]
    public void An_accountant_cannot_invite_an_admin_nor_give_their_role_for_more_companies()
    {
        var kernel = WithAdminAndAccountant();

        Refused(Run(kernel, As(P), InviteMari(invitation: NewId(), email: "x@example.com", roles: [new RoleGrant("Admin")])), "roles[0].role");
        Refused(Run(kernel, As(P), InviteMari(invitation: NewId(), email: "y@example.com", roles: [new RoleGrant("Accountant")])), "roles[0].role");
        Assert.True(Run(kernel, As(P), InviteMari(invitation: NewId(), email: "z@example.com", roles: [new RoleGrant("Accountant", [C1])])).Succeeded);
    }

    [Fact]
    public void An_accountant_cannot_assign_admin_even_to_themselves_and_an_agent_is_bounded_by_its_person()
    {
        var kernel = WithAdminAndAccountant();
        var agent = Tenant with { Actor = new Actor(NewId().ToString("D"), ActorKind.Agent), OnBehalfOf = new Actor(P.ToString("D"), ActorKind.Person) };

        Refused(Run(kernel, As(P), new AssignRole(NewId(), P, "Admin")), "role");
        Refused(Run(kernel, agent, new AssignRole(NewId(), P, "Admin")), "role");
        Assert.Equal(KernelJson.Canonical(new RoleGrant[] { new("Accountant", [C1]) }), KernelJson.Canonical(kernel.State<MembershipState>(IdentityStreams.Membership(P))!.Roles));
    }

    [Fact]
    public void A_principal_without_a_membership_grants_nothing_and_an_admin_grants_admin()
    {
        var kernel = WithAdminAndAccountant();

        Refused(Run(kernel, As(Q), new AssignRole(NewId(), P, "Accountant", [C1, C2])), "role");
        Assert.True(Run(kernel, As(Admin), new AssignRole(NewId(), P, "Admin")).Succeeded);
        Assert.True(Run(kernel, Tenant with { Actor = new Actor("seed", ActorKind.System) }, new AssignRole(NewId(), P, "Accountant", [C1, C2])).Succeeded);
    }

    // ---- Re-review major 1: definitions, removals and revocations are under the ceiling too ----------------------

    private static readonly Guid Bob = new("00000000-0000-4000-8000-00000000b0b0");
    private static readonly CommandContext System = Tenant with { Actor = new Actor("seed", ActorKind.System) };

    /// <summary>Admin (person <see cref="Admin"/>, Admin for every company), Mari (Accountant for C1) and Bob, a narrow identity admin: role PeopleAdmin [People = identity.*].</summary>
    private static InMemoryKernel WithNarrowIdentityAdmin()
    {
        var kernel = WithAdminAndAccountant();
        var invitation = NewId();
        foreach (var command in new Command[]
        {
            new DefinePermissionSet(NewId(), "People", ["identity.*"]),
            new DefineRole(NewId(), "PeopleAdmin", ["People"]),
            InviteMari(invitation: invitation, email: "bob@example.com", roles: [new RoleGrant("PeopleAdmin")]),
            AcceptMari(invitation: invitation, person: Bob, email: "bob@example.com", identity: new LinkedIdentity(EntraIssuer, "bob")),
        })
        {
            Assert.True(kernel.Execute(System, CommandPlan.Of(command)).Succeeded, command.GetType().Name);
        }

        return kernel;
    }

    private static void RefusedOn(ExecutionResult result, string field) => Refused(result, field);

    [Fact]
    public void A_narrow_identity_admin_cannot_redefine_their_own_set_to_everything_nor_add_everything_to_their_role()
    {
        var kernel = WithNarrowIdentityAdmin();

        RefusedOn(Run(kernel, As(Bob), new DefinePermissionSet(NewId(), "People", ["*"])), "commands[0]");
        RefusedOn(Run(kernel, As(Bob), new DefineRole(NewId(), "PeopleAdmin", ["People", "Everything"])), "permissionSets[1]");
        Assert.Equal(KernelJson.Canonical(new PermissionSetState("People", ["identity.*"])), KernelJson.Canonical(kernel.State<PermissionSetState>(IdentityStreams.PermissionSet("People"))));
        Assert.Equal(KernelJson.Canonical(new RoleState("PeopleAdmin", ["People"])), KernelJson.Canonical(kernel.State<RoleState>(IdentityStreams.Role("PeopleAdmin"))));
    }

    [Fact]
    public void A_role_given_within_the_ceiling_cannot_be_widened_afterwards()
    {
        var kernel = WithNarrowIdentityAdmin();
        Assert.True(Run(kernel, As(Bob), new DefinePermissionSet(NewId(), "Clerking", ["identity.invite-person"])).Succeeded);
        Assert.True(Run(kernel, As(Bob), new DefineRole(NewId(), "Clerk", ["Clerking"])).Succeeded);
        Assert.True(Run(kernel, As(Bob), InviteMari(invitation: NewId(), email: "clerk@example.com", roles: [new RoleGrant("Clerk")])).Succeeded);

        RefusedOn(Run(kernel, As(Bob), new DefinePermissionSet(NewId(), "Clerking", ["identity.invite-person", "sales.*"])), "commands[1]");
        RefusedOn(Run(kernel, As(Bob), new DefineRole(NewId(), "Clerk", ["Clerking", "Bookkeeping"])), "permissionSets[1]");
    }

    [Fact]
    public void A_narrow_identity_admin_can_neither_demote_nor_revoke_a_full_admin()
    {
        var kernel = WithNarrowIdentityAdmin();

        RefusedOn(Run(kernel, As(Bob), new RemoveRole(NewId(), Admin, "Admin")), "role");
        RefusedOn(Run(kernel, As(Bob), new RevokeMembership(NewId(), Admin)), "personId");
        Assert.Equal(MemberStatus.Active, kernel.State<MembershipState>(IdentityStreams.Membership(Admin))?.Status);
        Assert.True(Run(kernel, As(Admin), new RemoveRole(NewId(), Bob, "PeopleAdmin")).Succeeded);
    }

    [Theory]
    [InlineData("*", "sales.post-invoice", true)]
    [InlineData("*", "*", true)]
    [InlineData("sales.*", "*", false)]
    [InlineData("sales.*", "sales.*", true)]
    [InlineData("sales.*", "sales.invoice.*", true)]
    [InlineData("sales.invoice.*", "sales.*", false)]
    [InlineData("sales.*", "sales.post-invoice", true)]
    [InlineData("sales.post-invoice", "sales.*", false)]
    [InlineData("sales.post-invoice", "sales.post-invoice", true)]
    [InlineData("sales.*", "salesx.post", false)]
    public void A_held_pattern_covers_a_granted_one_only_when_it_matches_everything_it_does(string held, string granted, bool covers) =>
        Assert.Equal(covers, CommandPattern.Covers(held, granted));
}

/// <summary>Security review of PR #261 on the real host: redirect URIs (M1), identity history, Entra edges. Needs Docker.</summary>
public sealed class IdentityReviewHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string WebScopes = "openid customer.write sales.post";
    private const string Mari = "mari@contoso.test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- M1: no localhost redirect for the web app in production ----------------------------------------------

    [Fact]
    public async Task M1_a_production_web_app_has_only_the_configured_redirect_uris()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(
            postgres, fake, extraArgs: [.. TestKeys.A.ToArgs(), "--Identity:WebRedirectUris:0=https://app.newdayerp.example/signin-callback"], environment: "Production");

        var uris = await RedirectUrisAsync(host.App, DevTenant.WebClientId);

        Assert.Equal(["https://app.newdayerp.example/signin-callback"], uris);
        Assert.All(await PostLogoutUrisAsync(host.App, DevTenant.WebClientId), u => Assert.StartsWith("https://app.newdayerp.example/", u, StringComparison.Ordinal));
    }

    [Fact]
    public async Task M1_development_keeps_the_local_redirect_uris()
    {
        await using var host = await EntraHost.StartAsync(postgres, fake: null);

        Assert.Contains(DevTenant.WebRedirectUri.ToString(), await RedirectUrisAsync(host.App, DevTenant.WebClientId));
    }

    [Theory]
    [InlineData("http://app.newdayerp.example/signin-callback")]
    [InlineData("/signin-callback")]
    public async Task M1_an_http_redirect_uri_off_loopback_refuses_to_start(string uri)
    {
        string[] args = ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}", $"--Identity:WebRedirectUris:0={uri}"];

        var error = await StartupErrorAsync(args);

        Assert.Contains("Identity:WebRedirectUris", error.Message, StringComparison.Ordinal);
    }

    // ---- Entra hardening ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("unsigned")]
    [InlineData("two-audiences-without-azp")]
    public async Task An_unsigned_or_multi_audience_ID_token_signs_nobody_in(string defect)
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [new RoleGrant("Accountant", [DevTenant.DemoCompanyId])], invitation));
        var mari = defect == "unsigned" ? new EntraUser(Mari) { Unsigned = true } : new EntraUser(Mari) { ExtraAudience = "00000000-0000-4000-8000-00000000beef" };
        var browser = new TestBrowser(host.Client);

        var walk = await EntraFlow.WalkAsync(browser, fake, IdentityTestHost.WebRequest(WebScopes).Url(), mari);

        Assert.Single(fake.TokenRequests);
        Assert.True(walk.Status == HttpStatusCode.Forbidden, $"Expected a refusal page; got {walk}");
        Assert.Contains(IdentityErrors.SignInFailed, walk.Body, StringComparison.Ordinal);
        Assert.Equal(InvitationStatus.Pending, (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.Status);
    }

    [Fact]
    public async Task A_callback_carrying_an_id_token_is_refused_before_any_code_is_redeemed()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        await host.GivenAsync(EntraHost.Invite(Mari, [new RoleGrant("Accountant", [DevTenant.DemoCompanyId])]));
        var browser = new TestBrowser(host.Client);
        var callback = fake.Authorize(await EntraFlow.ReachEntraAsync(browser, IdentityTestHost.WebRequest(WebScopes).Url()), new EntraUser(Mari));

        var walk = await EntraFlow.DeliverAsync(browser, callback with { Fields = [.. callback.Fields, new("id_token", "eyJhbGciOiJub25lIn0.e30.")] });

        Assert.True(walk.Status == HttpStatusCode.Forbidden, $"Expected a refusal page; got {walk}");
        Assert.Contains(IdentityErrors.SignInFailed, walk.Body, StringComparison.Ordinal);
        Assert.Empty(fake.TokenRequests);
    }

    [Theory]
    [InlineData("https://login.fake-entra.test/c0000000-0000-4000-8000-0000000000c1/v2.0", "Testing", "names one directory")]
    [InlineData("https://login.fake-entra.test/contoso.onmicrosoft.com/v2.0", "Testing", "names one directory")]
    [InlineData("http://login.fake-entra.test/organizations/v2.0", "Production", "https")]
    public async Task A_single_directory_or_plain_http_authority_refuses_to_start(string authority, string environment, string reason)
    {
        using var fake = new FakeEntra();
        string[] args =
        [
            $"--environment={environment}",
            $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}",
            .. TestKeys.A.ToArgs(),
            .. EntraHost.EntraArgs(fake).Where(a => !a.StartsWith("--Identity:Entra:Authority", StringComparison.Ordinal)),
            $"--Identity:Entra:Authority={authority}",
        ];

        var error = await StartupErrorAsync(args);

        Assert.Contains("Identity:Entra:Authority", error.Message, StringComparison.Ordinal);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
    }

    // ---- identity history needs identity.admin ----------------------------------------------------------------

    [Fact]
    public async Task The_history_of_an_identity_record_is_for_identity_admins_only()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, "openid identity.admin")).RequireAccessToken();
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write sales.post")).RequireAccessToken();
        var path = $"/history/{IdentityStreams.MembershipCategory}/{DevTenant.AdminPersonId:D}";

        using (var refused = await GetAsync(host, path, accountant))
        {
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        }

        using var allowed = await GetAsync(host, path, admin);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    // ---- Re-review major 2: reads stay in the tenant ----------------------------------------------------------------

    private static readonly TenantId Other = new(new Guid("00000000-0000-4000-8000-0000000000e3"));

    /// <summary>An invitation made by a command of another tenant in the same kernel database.</summary>
    private static async Task<Guid> InviteInOtherTenantAsync(IdentityTestHost host)
    {
        var kernel = host.App.Services.GetRequiredService<IKernel>();
        var invitation = Guid.NewGuid();
        var result = await kernel.ExecuteAsync(
            new CommandContext(Other, new CompanyId(Guid.Empty), new Actor("seed", ActorKind.System)),
            new InvitePerson(Guid.NewGuid(), invitation, "stranger@other.example", EntraHost.Today.AddDays(7), []),
            Ct);
        Assert.True(result.Succeeded, KernelJson.Canonical(result.Errors));
        return invitation;
    }

    [Fact]
    public async Task Another_tenants_invitation_is_neither_in_the_people_list_nor_its_history()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, "openid identity.admin")).RequireAccessToken();
        var invitation = await InviteInOtherTenantAsync(host);

        var rows = ReadSurface.Arr(await ReadSurface.OkAsync(host, "/queries/" + IdentityReadNames.People, admin, ReadSurface.DemoId));
        Assert.DoesNotContain(rows, r => ReadSurface.Str(r?["email"]) == "stranger@other.example");
        Assert.Contains(rows, r => ReadSurface.Str(r?["email"]) == DevTenant.Admin);

        using var history = await GetAsync(host, $"/history/{IdentityStreams.InvitationCategory}/{invitation:D}", admin);
        Assert.Equal(HttpStatusCode.NotFound, history.StatusCode);
        using var own = await GetAsync(host, $"/history/{IdentityStreams.MembershipCategory}/{DevTenant.AdminPersonId:D}", admin);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
    }

    // ---- Re-review minor 3: a sign-out hint must name the person signed in ------------------------------------------

    [Fact]
    public async Task A_sign_out_with_someone_elses_id_token_or_without_a_session_asks_first()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var request = IdentityTestHost.WebRequest("openid customer.write");
        var accountantBrowser = new TestBrowser(host.Client);
        var accountant = await OAuthFlow.AuthorizeAsync(accountantBrowser, request, DevTenant.Accountant);
        var accountantIdToken = (await OAuthFlow.RedeemCodeAsync(host.Client, request, accountant.Code!)).IdToken!;
        var adminBrowser = new TestBrowser(host.Client);
        Assert.NotNull((await OAuthFlow.AuthorizeAsync(adminBrowser, IdentityTestHost.WebRequest("openid customer.write"), DevTenant.Admin)).Code);
        var url = $"{IdentityPaths.EndSession}?id_token_hint={Uri.EscapeDataString(accountantIdToken)}&post_logout_redirect_uri={Uri.EscapeDataString(new Uri(DevTenant.WebRedirectUri, "/").AbsoluteUri)}";

        using (var foreign = await adminBrowser.GetAsync(url))
        {
            Assert.Equal(HttpStatusCode.OK, foreign.StatusCode);
            Assert.True(Html.IsConsentPage(await foreign.Content.ReadAsStringAsync(Ct)), "Someone else's hint must get the confirmation page");
        }

        Assert.NotNull((await OAuthFlow.AuthorizeAsync(adminBrowser, IdentityTestHost.WebRequest("openid customer.write"), signInAs: null)).Code);

        using var noSession = await new TestBrowser(host.Client).GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, noSession.StatusCode);
        Assert.True(Html.IsConsentPage(await noSession.Content.ReadAsStringAsync(Ct)), "A hint without a session must get the confirmation page");
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private static async Task<HttpResponseMessage> GetAsync(IdentityTestHost host, string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DevTenant.DemoCompanyId.ToString("D"));
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<string[]> RedirectUrisAsync(WebApplication app, string clientId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var application = await applications.FindByClientIdAsync(clientId, Ct) ?? throw new InvalidOperationException($"{clientId} must be registered");
        return [.. (await applications.GetRedirectUrisAsync(application, Ct)).Order(StringComparer.Ordinal)];
    }

    private static async Task<string[]> PostLogoutUrisAsync(WebApplication app, string clientId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var application = await applications.FindByClientIdAsync(clientId, Ct) ?? throw new InvalidOperationException($"{clientId} must be registered");
        return [.. await applications.GetPostLogoutRedirectUrisAsync(application, Ct)];
    }

    private static async Task<InvalidOperationException> StartupErrorAsync(string[] args)
    {
        try
        {
            var builder = NewDayHost.CreateBuilder(args, [new FinanceModule()]);
            builder.WebHost.UseTestServer();
            await using var app = builder.Build();
            app.MapNewDay();
            await app.StartAsync(Ct);
            await app.StopAsync(Ct);
        }
        catch (InvalidOperationException e)
        {
            return e;
        }

        Assert.Fail("The host must refuse to start.");
        throw new InvalidOperationException("unreachable");
    }
}
