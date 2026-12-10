using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Issue #42: the Azure dev environment runs as Staging with Key Vault keys and <c>Identity:DevPasswordSignIn</c>:
/// the seeded dev users sign in with a per-user password from Key Vault instead of the password-less dev page.
/// The host is reached over https, as behind the ingress. Needs Docker.
/// </summary>
public sealed partial class DevPasswordSignInTests(Postgres postgres) : IClassFixture<Postgres>
{
    // Test-only passwords, never real secrets.
    private const string AdminPassword = "Test-Only-Admin-Pw-7f3a";
    private const string AccountantPassword = "Test-Only-Accountant-Pw-2b9c";
    private const string Scope = "openid offline_access customer.write sales.post setup.admin identity.admin";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Staging, store, Key Vault certificates, admin's password configured; accountant's only when given.</summary>
    private async Task<ConfiguredHost> StartStagingAsync(bool passwordSignIn = true, string? accountantPassword = null, string? database = null)
    {
        string[] args =
        [
            "--environment=Staging",
            $"--ConnectionStrings:{NewDayHost.DatabaseName}={database ?? await postgres.CreateDatabaseAsync()}",
            .. TestKeys.A.ToArgs(),
            $"--Secrets:identity-dev-password-admin={AdminPassword}",
        ];
        if (passwordSignIn)
        {
            args = [.. args, "--Identity:DevPasswordSignIn=true"];
        }

        if (accountantPassword is not null)
        {
            args = [.. args, $"--Secrets:identity-dev-password-accountant={accountantPassword}"];
        }

        return await ConfiguredHost.StartAsync(args, ConfiguredHost.Https);
    }

    [Fact]
    public async Task The_sign_in_page_asks_for_a_user_and_a_password_and_does_not_list_the_dev_users()
    {
        // [SCENARIO] The Azure dev environment is on the internet: the page must ask for credentials, and listing
        // admin@dev / accountant@dev would hand an attacker the user names to guess passwords for.
        await using var host = await StartStagingAsync();
        var browser = new TestBrowser(host.Client);
        var signInUrl = await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(Scope));

        using var page = await browser.GetAsync(signInUrl);
        var html = await page.Content.ReadAsStringAsync(Ct);

        IdentityTestHost.ExpectStatus(page.StatusCode, HttpStatusCode.OK, $"The password sign-in page must load; got {page.StatusCode}: {html}");
        var action = Html.FormAction(html);
        Assert.True(
            string.IsNullOrEmpty(action) || string.Equals(action.Split('?')[0], IdentityPaths.SignIn, StringComparison.OrdinalIgnoreCase)
                || action.Split('?')[0].EndsWith(IdentityPaths.SignIn, StringComparison.OrdinalIgnoreCase),
            $"The sign-in form must post to {IdentityPaths.SignIn}; its action is '{action}'");
        var inputs = PasswordFlow.Inputs(html);
        Assert.Contains(inputs, i => i.Name == "user" && i.Type == "text");
        Assert.Contains(inputs, i => i.Name == "password" && string.Equals(i.Type, "password", StringComparison.OrdinalIgnoreCase));
        var returnUrl = Assert.Single(inputs, i => i.Name == "returnUrl");
        Assert.Equal("hidden", returnUrl.Type, ignoreCase: true);
        Assert.StartsWith(IdentityPaths.Authorize, returnUrl.Value, StringComparison.Ordinal);
        var antiforgery = Assert.Single(inputs, i => i.Name == OAuthFlow.AntiforgeryField);
        Assert.Equal("hidden", antiforgery.Type, ignoreCase: true);
        Assert.False(string.IsNullOrEmpty(antiforgery.Value), "The password sign-in form must carry an antiforgery token");
        Assert.DoesNotContain(DevTenant.Admin, html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(DevTenant.Accountant, html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_right_password_signs_in_and_redirects_to_the_local_return_url()
    {
        // [SCENARIO] Signing in is what the rest of the OAuth flow builds on: the session cookie, then back to
        // where the person came from (here a plain local page).
        await using var host = await StartStagingAsync();
        var browser = new TestBrowser(host.Client);
        const string ReturnUrl = "/after-sign-in?step=1";

        using var response = await PasswordFlow.PostSignInAsync(browser, $"{IdentityPaths.SignIn}?ReturnUrl={Uri.EscapeDataString(ReturnUrl)}", DevTenant.Admin, AdminPassword);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(ReturnUrl, OAuthFlow.LocationOf(response)?.PathAndQuery);
        Assert.True(PasswordFlow.SetsSignInCookie(response), $"A successful sign-in must set the {PasswordFlow.SignInCookie} cookie");
    }

    [Theory]
    [InlineData(DevTenant.Admin, "not-the-password")]
    [InlineData(DevTenant.Admin, "test-only-admin-pw-7f3a")]
    [InlineData(DevTenant.Admin, "TEST-ONLY-ADMIN-PW-7F3A")]
    [InlineData(DevTenant.Admin, AdminPassword + " ")]
    [InlineData(DevTenant.Admin, "Test-Only-Admin-Pw-7f3")]
    [InlineData(DevTenant.Admin, "")]
    [InlineData(DevTenant.Admin, null)]
    [InlineData("nobody@dev", AdminPassword)]
    [InlineData(DevTenant.Accountant, AdminPassword)]
    [InlineData(DevTenant.Accountant, "")]
    public async Task A_failed_sign_in_is_refused_and_leaves_no_session(string user, string? password)
    {
        // [SCENARIO] Only the exact password (case-sensitive, nothing trimmed) signs in. An unknown user, and a
        // user whose password secret is not configured (accountant@dev here), cannot sign in with anything,
        // in particular not with an empty password or another user's password.
        await using var host = await StartStagingAsync();
        var browser = new TestBrowser(host.Client);
        var request = IdentityTestHost.WebRequest(Scope);
        var signInUrl = await OAuthFlow.ChallengeAsync(browser, request);

        using (var response = await PasswordFlow.PostSignInAsync(browser, signInUrl, user, password))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Null(OAuthFlow.LocationOf(response));
            Assert.False(PasswordFlow.SetsSignInCookie(response), $"A refused sign-in must not set the {PasswordFlow.SignInCookie} cookie");
        }

        // Still no session: the authorization request goes back to the sign-in page.
        _ = await OAuthFlow.ChallengeAsync(browser, request);
    }

    [Fact]
    public async Task Every_kind_of_failed_sign_in_answers_the_same()
    {
        // [SCENARIO] If "unknown user" and "wrong password" answered differently, the page would tell an attacker
        // which user names exist (user enumeration). The antiforgery token in a re-rendered form is the only
        // part allowed to differ, as it is fresh on every response.
        await using var host = await StartStagingAsync();
        (string User, string? Password)[] failures =
        [
            (DevTenant.Admin, "not-the-password"),
            (DevTenant.Admin, ""),
            (DevTenant.Admin, null),
            ("nobody@dev", AdminPassword),
            (DevTenant.Accountant, AdminPassword),
        ];

        var bodies = new List<string>();
        foreach (var (user, password) in failures)
        {
            var browser = new TestBrowser(host.Client);
            var signInUrl = await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(Scope));
            using var response = await PasswordFlow.PostSignInAsync(browser, signInUrl, user, password);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            bodies.Add(WithoutAntiforgeryValues(await response.Content.ReadAsStringAsync(Ct)));
        }

        Assert.Single(bodies.Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Each_dev_user_signs_in_with_their_own_password_only()
    {
        // [SCENARIO] Passwords are per user (one Key Vault secret each): the accountant signs in as the accountant
        // with the accountant's password, and the admin's password does not open the accountant's account.
        await using var host = await StartStagingAsync(accountantPassword: AccountantPassword);
        var browser = new TestBrowser(host.Client);
        var signInUrl = await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(Scope));
        using (var wrong = await PasswordFlow.PostSignInAsync(browser, signInUrl, DevTenant.Accountant, AdminPassword))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        }

        var token = await PasswordFlow.SignInWebAsync(host, DevTenant.Accountant, AccountantPassword, Scope);
        var me = await host.MeAsync(token.RequireAccessToken());

        Assert.Equal(DevTenant.AccountantPersonId.ToString("D"), me.Subject);
        Assert.Equal(ActorKind.Person, me.Kind);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    public async Task The_right_password_with_a_return_url_to_another_site_is_refused(string destination)
    {
        // [SCENARIO] The open-redirect rule of the password-less page holds in password mode too: a phishing link
        // must not send a person who just typed their password to another site.
        await using var host = await StartStagingAsync();
        var browser = new TestBrowser(host.Client);
        var signInUrl = await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(Scope));

        using var response = await PasswordFlow.PostSignInAsync(browser, signInUrl, DevTenant.Admin, AdminPassword, returnUrl: destination);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(OAuthFlow.LocationOf(response));
    }

    [Fact]
    public async Task The_right_password_without_the_antiforgery_token_is_refused()
    {
        // [SCENARIO] Login CSRF: without antiforgery another site could sign a visitor in to the dev tenant
        // with a password it knows, and then see what the visitor does there.
        await using var host = await StartStagingAsync();
        var browser = new TestBrowser(host.Client);
        var signInUrl = await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(Scope));
        var form = (await OAuthFlow.SignInFormAsync(browser, signInUrl))
            .With("user", DevTenant.Admin)
            .With("password", AdminPassword)
            .Without(OAuthFlow.AntiforgeryField);

        using var response = await browser.PostFormAsync(form.Action, form.Fields);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(PasswordFlow.SetsSignInCookie(response), "A sign-in without antiforgery must not start a session");
    }

    [Fact]
    public async Task The_web_app_signs_in_with_a_password_and_gets_a_token_for_admin()
    {
        // [SCENARIO] The point of the Azure dev environment: the web app runs the real code + PKCE flow against
        // the deployed token service and acts as admin@dev.
        await using var host = await StartStagingAsync();

        var token = await PasswordFlow.SignInWebAsync(host, DevTenant.Admin, AdminPassword, Scope);
        var me = await host.MeAsync(token.RequireAccessToken());

        Assert.Equal(DevTenant.AdminPersonId.ToString("D"), me.Subject);
        Assert.Equal(ActorKind.Person, me.Kind);
        Assert.Equal(DevTenant.TenantId, me.Tenant);
        Assert.Equal(DevTenant.WebClientId, me.ClientId);
    }

    [Fact]
    public async Task An_mcp_client_connects_after_password_sign_in_and_consent()
    {
        // [SCENARIO] Claude connects to the Azure dev environment over MCP: the person signs in with the password,
        // accepts the consent page, and the client acts as an agent on that person's behalf.
        await using var host = await StartStagingAsync();
        var request = new AuthorizeRequest(DevTenant.McpClientId, IdentityTestHost.NewMcpRedirect(), "openid customer.write")
        {
            Resource = new Uri(ConfiguredHost.Https, "mcp").AbsoluteUri,
        };

        var outcome = await PasswordFlow.AuthorizeAsync(new TestBrowser(host.Client), request, DevTenant.Admin, AdminPassword, consent: "accept");
        var code = outcome.Code ?? throw new InvalidOperationException($"The MCP client must get a code after password sign-in and consent; got {outcome}");
        var token = await OAuthFlow.RedeemCodeAsync(host.Client, request, code);
        var me = await host.MeAsync(token.RequireAccessToken());

        Assert.Equal(ActorKind.Agent, me.Kind);
        Assert.Equal(DevTenant.AdminPersonId.ToString("D"), me.OnBehalfOf);
        Assert.Equal(DevTenant.McpClientId, me.ClientId);
    }

    [Fact]
    public async Task Password_sign_in_seeds_the_dev_tenant_and_its_users_in_staging()
    {
        // [SCENARIO] The dev users must exist before anyone can sign in as them: the flag seeds the dev tenant
        // at startup in Staging as it is in Testing.
        await using var host = await StartStagingAsync();

        await using var scope = host.App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var emails = await db.Persons.Select(p => p.Email).ToListAsync(Ct);

        Assert.True(await db.Tenants.AnyAsync(t => t.Id == DevTenant.TenantId, Ct), "The dev tenant must be seeded");
        Assert.Contains(DevTenant.Admin, emails);
        Assert.Contains(DevTenant.Accountant, emails);
    }

    [Fact]
    public async Task Without_the_flag_staging_has_no_sign_in_page()
    {
        // [SCENARIO] A deployed host without password sign-in has no way to sign in yet (Entra comes later), and
        // in particular no page that could be talked into signing someone in as a dev user.
        await using var host = await StartStagingAsync(passwordSignIn: false);

        using var response = await host.GetAsync($"{IdentityPaths.SignIn}?ReturnUrl=%2F");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Without_the_flag_staging_answers_an_authorization_request_with_an_error_not_a_sign_in_page()
    {
        // [SCENARIO] With no sign-in method on, the token service must not send the browser to a page that does
        // not exist; it answers the client with an OAuth error (such as login_required) and issues no code.
        await using var host = await StartStagingAsync(passwordSignIn: false);
        var request = IdentityTestHost.WebRequest(Scope);

        using var response = await new TestBrowser(host.Client).GetAsync(request.Url());
        var location = OAuthFlow.LocationOf(response);
        var outcome = await OAuthFlow.OutcomeAsync(response, request);

        Assert.False(
            location is not null && location.AbsolutePath.StartsWith(IdentityPaths.SignIn, StringComparison.OrdinalIgnoreCase),
            $"Without a sign-in method the authorization request must not redirect to {IdentityPaths.SignIn}; got {outcome}");
        Assert.Null(outcome.Code);
        Assert.True(
            outcome.Error is not null || (int)outcome.Status is >= 400 and < 500,
            $"The authorization request must end in an OAuth error; got {outcome}");
    }

    [Fact]
    public async Task Without_the_flag_staging_seeds_no_dev_users()
    {
        // [SCENARIO] Well-known users with well-known names must not appear in a deployed database nobody asked
        // to seed.
        await using var host = await StartStagingAsync(passwordSignIn: false);

        await using var scope = host.App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

        Assert.False(await db.Persons.AnyAsync(Ct), "Staging without Identity:DevPasswordSignIn must seed no persons");
        Assert.False(await db.Tenants.AnyAsync(t => t.Id == DevTenant.TenantId, Ct), "Staging without Identity:DevPasswordSignIn must not seed the dev tenant");
    }

    private static string WithoutAntiforgeryValues(string body) =>
        AntiforgeryValue().Replace(body, "${prefix}${quote}");

    // The value of the antiforgery input, in either attribute order.
    [GeneratedRegex(@"(?<prefix>name\s*=\s*[""']__RequestVerificationToken[""'][^>]*?value\s*=\s*)(?<quote>[""'])[^""']*[""']|(?<prefix>value\s*=\s*)(?<quote>[""'])[^""']*[""'](?=[^>]*name\s*=\s*[""']__RequestVerificationToken[""'])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AntiforgeryValue();
}
