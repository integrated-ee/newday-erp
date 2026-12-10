using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec I2 and I3 (slice 1, section 2): the API refuses callers without a token (401), and a command needs
/// its one scope plus a role in the target company (403 naming what is missing). The command context comes
/// from the token, never the payload. Needs Docker.
/// </summary>
public sealed class CommandAuthorizationTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AccountantAsksForEverything = "openid customer.write sales.post setup.admin identity.admin";
    private const string AdminEverything = "openid customer.write sales.post setup.admin identity.admin";
    private const string CompanyCreate = "/test/company.create";

    private static readonly string CustomerCreateInDemo = IdentityTestHost.CommandPath(DevTenant.DemoCompanyId, "customer.create");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- I2: no token, 401 ----

    [Fact]
    public async Task I2_without_a_token_the_api_answers_401_with_a_bearer_challenge()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        using (var me = await host.GetAsync(IdentityPaths.Me, accessToken: null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        }

        foreach (var path in new[] { CompanyCreate, CustomerCreateInDemo })
        {
            using var response = await host.PostCommandAsync(path, accessToken: null);
            // The challenge tells OAuth clients (MCP included) to fetch a bearer token.
            Assert.Contains(response.Headers.WwwAuthenticate, h => string.Equals(h.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase));
            var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Unauthorized);
            Assert.Equal(AccessErrorCodes.Unauthenticated, error.Code);
        }
    }

    [Fact]
    public async Task I2_a_garbage_or_tampered_token_is_answered_401()
    {
        // [SCENARIO] A token is only as good as its validation: a forged or altered token must count as no token.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var real = (await host.SignInWebAsync(DevTenant.Admin, AdminEverything)).RequireAccessToken();

        foreach (var token in new[] { "not-a-token", Tamper(real) })
        {
            using (var me = await host.GetAsync(IdentityPaths.Me, token))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
            }

            using var response = await host.PostCommandAsync(CompanyCreate, token);
            var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Unauthorized);
            Assert.Equal(AccessErrorCodes.Unauthenticated, error.Code);
        }
    }

    [Fact]
    public async Task I2_the_sign_in_cookie_alone_does_not_authenticate_api_calls()
    {
        // [SCENARIO] The sign-in cookie belongs to the token service's pages. If the API accepted it, any site the
        // admin visits could post commands with the admin's cookie (CSRF). The API takes bearer tokens only.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = new TestBrowser(host.Client);
        var outcome = await OAuthFlow.AuthorizeAsync(browser, IdentityTestHost.WebRequest(AdminEverything), DevTenant.Admin);
        Assert.NotNull(outcome.Code);
        Assert.True(browser.HasCookies, "The browser must hold the sign-in cookie for this test to mean anything");

        using (var me = await browser.GetAsync(IdentityPaths.Me))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, CompanyCreate) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        using var response = await browser.SendAsync(request);
        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Unauthorized);
        Assert.Equal(AccessErrorCodes.Unauthenticated, error.Code);
    }

    // ---- I3: scopes and roles, 403 ----

    [Fact]
    public async Task I3_accountant_without_the_setup_scope_is_refused_company_create_naming_the_scope()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        // The accountant asks for setup.admin too; the token service drops it because no role of theirs allows it.
        var token = await host.SignInWebAsync(DevTenant.Accountant, AccountantAsksForEverything);
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, token.Scopes);

        using var response = await host.PostCommandAsync(CompanyCreate, token.RequireAccessToken());

        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.MissingScope, error.Code);
        // The refusal names the scope so an agent or the UI can tell the person what to ask for.
        Assert.Equal(NewDayScopes.SetupAdmin, error.Rule);
        Assert.Contains(NewDayScopes.SetupAdmin, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task I3_the_missing_scope_named_is_the_one_the_command_needs()
    {
        // [SCENARIO] Guards against a refusal that always says "setup.admin": customer.create needs customer.write.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid sales.post");

        using var response = await host.PostCommandAsync(CustomerCreateInDemo, token.RequireAccessToken());

        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.MissingScope, error.Code);
        Assert.Equal(NewDayScopes.CustomerWrite, error.Rule);
    }

    [Fact]
    public async Task I3_admin_with_the_setup_scope_may_create_a_company_and_the_context_comes_from_the_token()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Admin, AdminEverything);

        using var response = await host.PostCommandAsync(CompanyCreate, token.RequireAccessToken());

        var context = await IdentityTestHost.ReadContextAsync(response);
        Assert.Equal(DevTenant.TenantId, context.Tenant);
        // Tenant-level command: no company.
        Assert.Equal(Guid.Empty, context.Company);
        // The actor is the person id, never the email.
        Assert.Equal(DevTenant.AdminPersonId.ToString("D"), context.ActorId);
        Assert.Equal(ActorKind.Person, context.ActorKind);
        Assert.Null(context.OnBehalfOfId);
    }

    [Fact]
    public async Task I3_a_role_is_not_enough_the_token_must_carry_the_scope()
    {
        // [SCENARIO] The admin's role would allow company.create, but this token was asked for customer.write
        // only. A token is a deliberately narrowed grant; the check must read the token's scopes, not the roles.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Admin, "openid customer.write");

        using var response = await host.PostCommandAsync(CompanyCreate, token.RequireAccessToken());

        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.MissingScope, error.Code);
        Assert.Equal(NewDayScopes.SetupAdmin, error.Rule);
    }

    [Fact]
    public async Task I3_accountant_may_create_a_customer_in_the_demo_company_with_the_company_from_the_route()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write");

        using var response = await host.PostCommandAsync(CustomerCreateInDemo, token.RequireAccessToken());

        var context = await IdentityTestHost.ReadContextAsync(response);
        Assert.Equal(DevTenant.TenantId, context.Tenant);
        Assert.Equal(DevTenant.DemoCompanyId, context.Company);
        Assert.Equal(DevTenant.AccountantPersonId.ToString("D"), context.ActorId);
        Assert.Equal(ActorKind.Person, context.ActorKind);
        Assert.Null(context.OnBehalfOfId);
    }

    [Fact]
    public async Task I3_the_company_can_come_from_the_X_Company_Id_header()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write");

        using var response = await host.PostCommandAsync("/test/customer.create", token.RequireAccessToken(), companyHeader: DevTenant.DemoCompanyId.ToString("D"));

        var context = await IdentityTestHost.ReadContextAsync(response);
        Assert.Equal(DevTenant.DemoCompanyId, context.Company);
    }

    [Fact]
    public async Task I3_the_route_company_wins_over_the_header()
    {
        // [SCENARIO] The route value is the company the URL names; a header must not redirect the command elsewhere.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write");

        using var response = await host.PostCommandAsync(CustomerCreateInDemo, token.RequireAccessToken(), companyHeader: Guid.NewGuid().ToString("D"));

        var context = await IdentityTestHost.ReadContextAsync(response);
        Assert.Equal(DevTenant.DemoCompanyId, context.Company);
    }

    [Fact]
    public async Task I3_accountant_is_not_permitted_in_a_company_where_they_have_no_role()
    {
        // [SCENARIO] Scopes say what kind of command; roles say in which company. The scope alone is not enough.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write");

        using var response = await host.PostCommandAsync(IdentityTestHost.CommandPath(Guid.NewGuid(), "customer.create"), token.RequireAccessToken());

        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.NotPermitted, error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    public async Task I3_a_company_level_command_without_a_valid_company_is_answered_400_company_required(string? companyHeader)
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write");

        using var response = await host.PostCommandAsync("/test/customer.create", token.RequireAccessToken(), companyHeader: companyHeader);

        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal(AccessErrorCodes.CompanyRequired, error.Code);
    }

    [Fact]
    public async Task I3_a_malformed_company_in_the_route_is_answered_400_company_required()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write");

        using var response = await host.PostCommandAsync("/test/not-a-guid/customer.create", token.RequireAccessToken());

        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal(AccessErrorCodes.CompanyRequired, error.Code);
    }

    [Fact]
    public async Task A_command_no_scope_covers_is_refused_unknown_command_even_for_the_admin()
    {
        // [SCENARIO] Each command needs exactly one scope. A command nobody mapped is not open to everyone; it is
        // closed to everyone, so a module cannot ship a command that bypasses authorization by forgetting a scope.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Admin, AdminEverything);

        using var response = await host.PostCommandAsync(IdentityTestHost.CommandPath(DevTenant.DemoCompanyId, "nosuchmodule.do-thing"), token.RequireAccessToken());

        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.UnknownCommand, error.Code);
    }

    [Fact]
    public async Task The_tenant_comes_from_the_token_never_from_the_payload_or_a_header()
    {
        // [SCENARIO] Platform tab: one token = one tenant; the tenant comes only from the token. A caller that
        // names another tenant in the body or a header must still act in its own tenant.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Admin, AdminEverything);
        var otherTenant = Guid.NewGuid().ToString("D");

        using var response = await host.PostCommandAsync(
            CompanyCreate,
            token.RequireAccessToken(),
            body: $$"""{"tenant":"{{otherTenant}}","tenantId":"{{otherTenant}}","nd_tenant":"{{otherTenant}}"}""",
            extraHeaders: [new("X-Tenant-Id", otherTenant), new("X-Tenant", otherTenant)]);

        var context = await IdentityTestHost.ReadContextAsync(response);
        Assert.Equal(DevTenant.TenantId, context.Tenant);
    }

    [Theory]
    [InlineData("suspended")]
    [InlineData("revoked")]
    [InlineData("ended")]
    [InlineData("not-yet-started")]
    public async Task I3_a_token_issued_while_the_membership_was_active_is_refused_once_it_is_not(string change)
    {
        // [SCENARIO] Revoking a person must take effect now, not when their tokens expire: access is checked against
        // the current membership on every call.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = (await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write")).RequireAccessToken();
        using (var before = await host.PostCommandAsync(CustomerCreateInDemo, token))
        {
            _ = await IdentityTestHost.ReadContextAsync(before);
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<MembershipRecord> all = db.Memberships;
            var memberships = await all.Where(m => m.TenantId == DevTenant.TenantId && m.PersonId == DevTenant.AccountantPersonId).ToListAsync(Ct);
            Assert.NotEmpty(memberships);
            foreach (var membership in memberships)
            {
                switch (change)
                {
                    case "suspended":
                        membership.Status = MembershipStatus.Suspended;
                        break;
                    case "revoked":
                        membership.Status = MembershipStatus.Revoked;
                        break;
                    case "ended":
                        membership.ValidFrom = today.AddDays(-30);
                        membership.ValidTo = today.AddDays(-2);
                        break;
                    case "not-yet-started":
                        membership.ValidFrom = today.AddDays(2);
                        membership.ValidTo = null;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(change), change, "Unknown membership change.");
                }
            }
        });

        using var after = await host.PostCommandAsync(CustomerCreateInDemo, token);

        var error = await IdentityTestHost.ReadErrorAsync(after, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.NoMembership, error.Code);
    }

    [Fact]
    public async Task I2_an_id_token_is_not_an_access_token()
    {
        // [SCENARIO] An ID token tells the client who signed in; it is not meant for the API, has a different audience
        // and can end up in places access tokens never do (logs, front-channel). The API must refuse it as a bearer.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Admin, AdminEverything);
        var idToken = token.IdToken ?? throw new InvalidOperationException($"The openid scope must yield an ID token: {token.Body}");

        using (var me = await host.GetAsync(IdentityPaths.Me, idToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        }

        using var response = await host.PostCommandAsync(CompanyCreate, idToken);
        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Unauthorized);
        Assert.Equal(AccessErrorCodes.Unauthenticated, error.Code);
    }

    [Fact]
    public async Task I3_a_tenant_level_command_ignores_a_company_header()
    {
        // [SCENARIO] company.create has no company: a stray X-Company-Id must neither refuse it nor end up in the
        // context, where it would make the command look as if it ran inside some (possibly foreign) company.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Admin, AdminEverything);

        using var response = await host.PostCommandAsync(CompanyCreate, token.RequireAccessToken(), companyHeader: Guid.NewGuid().ToString("D"));

        var context = await IdentityTestHost.ReadContextAsync(response);
        Assert.Equal(Guid.Empty, context.Company);
        Assert.Equal(DevTenant.TenantId, context.Tenant);
    }

    [Fact]
    public async Task Command_access_reports_the_scope_each_command_needs()
    {
        // [SCENARIO] REST, MCP and the UI all ask ICommandAccess; it must agree with the scope catalog.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        await using var scope = host.App.Services.CreateAsyncScope();
        var access = scope.ServiceProvider.GetRequiredService<ICommandAccess>();

        Assert.Equal(NewDayScopes.SetupAdmin, access.RequiredScope("company.create"));
        Assert.Equal(NewDayScopes.CustomerWrite, access.RequiredScope("customer.update"));
        Assert.Equal(NewDayScopes.SalesPost, access.RequiredScope("sales.post-invoice"));
        Assert.Null(access.RequiredScope("nosuchmodule.do-thing"));
    }

    /// <summary>Changes one character in the middle of a token segment (never a separator, never a segment's last character).</summary>
    private static string Tamper(string token)
    {
        var chars = token.ToCharArray();
        var i = chars.Length / 2;
        while (i < chars.Length - 2 && (chars[i] == '.' || chars[i + 1] == '.'))
        {
            i++;
        }

        chars[i] = chars[i] == 'Q' ? 'w' : 'Q';
        return new string(chars);
    }
}
