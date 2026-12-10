using System.Net;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// One token = one tenant (Platform tab). A person may belong to several tenants; roles and consent are per
/// tenant and never leak across, and a tenant is entered only through an active membership. A second tenant
/// "other" is seeded per test, where accountant@dev is Admin of everything. Needs Docker.
/// </summary>
public sealed class TenantIsolationTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string OtherSlug = "other";
    private const string EveryScope = "openid customer.write sales.post setup.admin identity.admin";
    private const string AgentScopes = "openid customer.write sales.post";

    [Fact]
    public async Task A_role_in_another_tenant_without_a_membership_there_grants_nothing()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        await SeedOtherTenantAsync(host, Guid.NewGuid(), withMembership: false);

        // [SCENARIO] Membership is the door to a tenant; a role assignment alone (left over, or planted) must not open it.
        var outcome = await OAuthFlow.AuthorizeAsync(
            new TestBrowser(host.Client), IdentityTestHost.WebRequest(EveryScope) with { Tenant = OtherSlug }, DevTenant.Accountant);
        Assert.Null(outcome.Code);
        Assert.Equal("access_denied", outcome.Error);

        // [SCENARIO] Nor may the Admin role in "other" widen what the accountant gets in dev.
        var dev = await host.SignInWebAsync(DevTenant.Accountant, EveryScope);
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, dev.Scopes);
        Assert.DoesNotContain(NewDayScopes.IdentityAdmin, dev.Scopes);
        using var response = await host.PostCommandAsync("/test/company.create", dev.RequireAccessToken());
        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.MissingScope, error.Code);
        Assert.Equal(NewDayScopes.SetupAdmin, error.Rule);
    }

    [Fact]
    public async Task With_a_membership_the_person_signs_in_to_the_other_tenant_and_acts_only_there()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var otherId = Guid.NewGuid();
        await SeedOtherTenantAsync(host, otherId, withMembership: true);

        var other = await host.SignInWebAsync(DevTenant.Accountant, EveryScope, tenant: OtherSlug);
        var me = await host.MeAsync(other.RequireAccessToken());

        Assert.Equal(otherId, me.Tenant);
        Assert.Equal(OtherSlug, me.TenantSlug);
        Assert.Equal(DevTenant.AccountantPersonId.ToString("D"), me.Subject);
        // Admin of everything in "other", tenant-wide.
        Assert.True(me.AllCompanies, "A role assignment with no company list is tenant-wide");
        Assert.Contains(NewDayScopes.SetupAdmin, other.Scopes);
        using (var response = await host.PostCommandAsync("/test/company.create", other.RequireAccessToken()))
        {
            var context = await IdentityTestHost.ReadContextAsync(response);
            Assert.Equal(otherId, context.Tenant);
        }

        // The same person in dev keeps only dev's roles.
        var dev = await host.SignInWebAsync(DevTenant.Accountant, EveryScope, tenant: DevTenant.Slug);
        var devMe = await host.MeAsync(dev.RequireAccessToken());
        Assert.Equal(DevTenant.TenantId, devMe.Tenant);
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, dev.Scopes);
    }

    [Fact]
    public async Task A_person_in_two_tenants_must_name_the_tenant()
    {
        // [SCENARIO] One token = one tenant. Picking one silently (the first, the oldest) could post into the wrong
        // books; the request must say which.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        await SeedOtherTenantAsync(host, Guid.NewGuid(), withMembership: true);

        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), IdentityTestHost.WebRequest(EveryScope), DevTenant.Accountant);

        Assert.Null(outcome.Code);
        Assert.Equal("access_denied", outcome.Error);
    }

    [Fact]
    public async Task Consent_given_in_one_tenant_is_asked_again_in_another()
    {
        // [SCENARIO] Agreeing that an agent may post sales in the dev books says nothing about the other tenant's
        // books. Consent is per tenant, so the person sees the page again; with prompt=none the client is told so.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = new TestBrowser(host.Client);
        var dev = IdentityTestHost.McpRequest(AgentScopes);
        var accepted = await OAuthFlow.AuthorizeAsync(browser, dev, DevTenant.Accountant, consent: "accept");
        Assert.True(accepted.Code is not null, $"Consent in dev must yield a code; got {accepted}");

        await SeedOtherTenantAsync(host, Guid.NewGuid(), withMembership: true);

        // Control: dev's consent is remembered, so prompt=none succeeds there.
        var devSilent = await OAuthFlow.AuthorizeAsync(
            browser, IdentityTestHost.McpRequest(AgentScopes) with { Tenant = DevTenant.Slug, Prompt = "none" }, signInAs: null);
        Assert.True(devSilent.Code is not null, $"prompt=none in dev, where consent was given, must yield a code; got {devSilent}");

        var otherPage = await OAuthFlow.AuthorizeAsync(
            browser, IdentityTestHost.McpRequest(AgentScopes) with { Tenant = OtherSlug }, signInAs: null, consent: null);
        Assert.Equal(HttpStatusCode.OK, otherPage.Status);
        Assert.Null(otherPage.Code);
        Assert.True(Html.IsConsentPage(otherPage.Body), $"Another tenant must ask for consent again; got {otherPage}");

        var otherSilent = await OAuthFlow.AuthorizeAsync(
            browser, IdentityTestHost.McpRequest(AgentScopes) with { Tenant = OtherSlug, Prompt = "none" }, signInAs: null);
        Assert.Null(otherSilent.Code);
        Assert.Equal("consent_required", otherSilent.Error);
    }

    /// <summary>Seeds tenant "other" where accountant@dev holds an Admin role over everything; optionally a membership.</summary>
    private static Task SeedOtherTenantAsync(IdentityTestHost host, Guid tenantId, bool withMembership)
    {
        var since = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30);
        return host.UpdateIdentityAsync(db =>
        {
            db.Tenants.Add(new TenantRecord { Id = tenantId, Slug = OtherSlug, Name = "Other tenant" });
            db.PermissionSets.Add(new PermissionSetRecord { Id = Guid.NewGuid(), TenantId = tenantId, Name = "Everything", Commands = ["*"] });
            db.Roles.Add(new RoleRecord { Id = Guid.NewGuid(), TenantId = tenantId, Name = "Admin", PermissionSets = ["Everything"] });
            db.RoleAssignments.Add(new RoleAssignmentRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PrincipalId = DevTenant.AccountantPersonId,
                Role = "Admin",
                Companies = null,
                ValidFrom = since,
                ValidTo = null,
            });
            if (withMembership)
            {
                db.Memberships.Add(new MembershipRecord
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    PersonId = DevTenant.AccountantPersonId,
                    Status = MembershipStatus.Active,
                    ValidFrom = since,
                    ValidTo = null,
                    GrantedBy = "test",
                });
            }

            return Task.CompletedTask;
        });
    }
}
