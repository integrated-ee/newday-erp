using System.Net;
using System.Text.Json;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec I1 (slice 1, section 2): the seeded dev users sign in on the web app and get a token from our own
/// token service, scoped to tenant <c>dev</c> and its companies. Also the OAuth hardening the Platform tab
/// asks for: code + PKCE with S256 only, ten-minute access tokens, no open redirects. Needs Docker.
/// </summary>
public sealed class TokenServiceTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string EveryScope = "openid offline_access customer.write sales.post setup.admin identity.admin";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task I1_admin_signs_in_on_the_web_app_and_gets_a_token_for_tenant_dev_and_all_its_companies()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var token = await host.SignInWebAsync(DevTenant.Admin, EveryScope);
        var me = await host.MeAsync(token.RequireAccessToken());

        // Persons are keyed by id, never by email: the subject is the person id although admin@dev signed in.
        Assert.Equal(DevTenant.AdminPersonId.ToString("D"), me.Subject);
        Assert.Equal(ActorKind.Person, me.Kind);
        Assert.Null(me.OnBehalfOf);
        // One token = one tenant, and it is tenant dev.
        Assert.Equal(DevTenant.TenantId, me.Tenant);
        Assert.Equal(DevTenant.Slug, me.TenantSlug);
        Assert.Equal(DevTenant.WebClientId, me.ClientId);
        // admin@dev holds the Admin role tenant-wide.
        Assert.True(me.AllCompanies, "admin@dev has a tenant-wide role, so the token must cover all companies");
        // The admin's roles allow every scope, so everything requested is granted.
        foreach (var scope in new[] { NewDayScopes.SetupAdmin, NewDayScopes.IdentityAdmin, NewDayScopes.CustomerWrite, NewDayScopes.SalesPost })
        {
            Assert.Contains(scope, token.Scopes);
            Assert.Contains(scope, me.Scopes);
        }
    }

    [Fact]
    public async Task I1_accountant_signs_in_and_gets_a_token_for_the_demo_company_only_without_setup_or_identity_scopes()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var token = await host.SignInWebAsync(DevTenant.Accountant, EveryScope);
        var me = await host.MeAsync(token.RequireAccessToken());

        Assert.Equal(DevTenant.AccountantPersonId.ToString("D"), me.Subject);
        Assert.Equal(ActorKind.Person, me.Kind);
        Assert.Equal(DevTenant.TenantId, me.Tenant);
        Assert.Equal(DevTenant.Slug, me.TenantSlug);
        // The accountant's role is on the demo company only.
        Assert.False(me.AllCompanies, "accountant@dev has no tenant-wide role");
        Assert.Equal([DevTenant.DemoCompanyId], me.Companies);
        // Granted = requested ∩ what the roles allow. Asking for more is not an error; the extra is dropped.
        Assert.Contains(NewDayScopes.CustomerWrite, token.Scopes);
        Assert.Contains(NewDayScopes.SalesPost, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.IdentityAdmin, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, me.Scopes);
        Assert.DoesNotContain(NewDayScopes.IdentityAdmin, me.Scopes);
    }

    [Fact]
    public async Task Access_tokens_are_bearer_tokens_that_live_at_most_ten_minutes_and_can_be_refreshed()
    {
        // [SCENARIO] Platform tab: access tokens live 10 minutes; offline_access gives a refresh token so the web
        // app does not send the person back to the sign-in page every 10 minutes.
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var token = await host.SignInWebAsync(DevTenant.Admin, "openid offline_access customer.write");

        Assert.Equal("bearer", token.TokenType, ignoreCase: true);
        Assert.InRange(token.ExpiresIn ?? 0L, 1L, 600L);
        var refreshToken = token.RefreshToken ?? throw new InvalidOperationException($"offline_access must yield a refresh token: {token.Body}");

        var refreshed = await OAuthFlow.RefreshAsync(host.Client, DevTenant.WebClientId, refreshToken);

        Assert.Equal(HttpStatusCode.OK, refreshed.Status);
        Assert.NotEqual(token.AccessToken, refreshed.AccessToken);
        Assert.InRange(refreshed.ExpiresIn ?? 0L, 1L, 600L);
        var me = await host.MeAsync(refreshed.RequireAccessToken());
        Assert.Equal(DevTenant.AdminPersonId.ToString("D"), me.Subject);
        Assert.Equal(DevTenant.TenantId, me.Tenant);
    }

    [Fact]
    public async Task Discovery_names_our_issuer_and_endpoints_and_allows_only_S256_for_PKCE()
    {
        // [SCENARIO] MCP clients and the web app find the endpoints through discovery. "plain" PKCE gives no
        // protection against a stolen code, so only S256 may be advertised; the password and implicit grants
        // have no place in OAuth 2.1 and the design names only code, client credentials and refresh.
        await using var host = await IdentityTestHost.StartAsync(postgres);

        using var response = await host.GetAsync("/.well-known/openid-configuration", accessToken: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var root = document.RootElement;

        Assert.Equal("http://localhost/", root.GetProperty("issuer").GetString());
        Assert.Equal("http://localhost" + IdentityPaths.Authorize, root.GetProperty("authorization_endpoint").GetString());
        Assert.Equal("http://localhost" + IdentityPaths.Token, root.GetProperty("token_endpoint").GetString());
        Assert.Equal(["S256"], Strings(root.GetProperty("code_challenge_methods_supported")));
        var grants = Strings(root.GetProperty("grant_types_supported"));
        Assert.Contains("authorization_code", grants);
        Assert.Contains("client_credentials", grants);
        Assert.Contains("refresh_token", grants);
        Assert.DoesNotContain("password", grants);
        Assert.DoesNotContain("implicit", grants);
    }

    [Fact]
    public async Task An_authorization_request_without_a_session_is_sent_to_the_sign_in_page()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = new TestBrowser(host.Client);

        var signIn = await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest("openid customer.write"));
        var form = await OAuthFlow.SignInFormAsync(browser, signIn);

        // The form carries the antiforgery token and brings the person back to the authorization request.
        Assert.False(string.IsNullOrEmpty(Html.Value(form.Fields, OAuthFlow.AntiforgeryField)), "The sign-in form must carry an antiforgery token");
        var returnUrl = Html.Value(form.Fields, "returnUrl") ?? "";
        Assert.StartsWith(IdentityPaths.Authorize, returnUrl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_code_redeemed_with_the_wrong_PKCE_verifier_is_refused_invalid_grant()
    {
        // [SCENARIO] PKCE is what stops an intercepted code (e.g. by another app on the loopback port) from
        // being redeemed: without the original verifier there is no token.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var request = IdentityTestHost.WebRequest("openid customer.write");
        var code = await CodeAsync(host, request, DevTenant.Accountant);

        var token = await OAuthFlow.RedeemCodeAsync(host.Client, request, code, verifier: Pkce.Create().Verifier);

        Assert.Equal(HttpStatusCode.BadRequest, token.Status);
        Assert.Equal("invalid_grant", token.Error);
        Assert.Null(token.AccessToken);
    }

    [Fact]
    public async Task A_code_redeemed_without_the_PKCE_verifier_is_refused()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var request = IdentityTestHost.WebRequest("openid customer.write");
        var code = await CodeAsync(host, request, DevTenant.Accountant);

        var token = await OAuthFlow.RedeemCodeAsync(host.Client, request, code, verifier: "");

        Assert.Equal(HttpStatusCode.BadRequest, token.Status);
        Assert.Null(token.AccessToken);
    }

    [Fact]
    public async Task A_code_can_be_redeemed_only_once()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var request = IdentityTestHost.WebRequest("openid customer.write");
        var code = await CodeAsync(host, request, DevTenant.Accountant);

        var first = await OAuthFlow.RedeemCodeAsync(host.Client, request, code);
        var second = await OAuthFlow.RedeemCodeAsync(host.Client, request, code);

        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.BadRequest, second.Status);
        Assert.Equal("invalid_grant", second.Error);
        Assert.Null(second.AccessToken);
    }

    [Fact]
    public async Task A_code_issued_to_the_web_app_cannot_be_redeemed_by_another_client()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var request = IdentityTestHost.WebRequest("openid customer.write");
        var code = await CodeAsync(host, request, DevTenant.Accountant);

        var token = await OAuthFlow.RedeemCodeAsync(host.Client, request, code, clientId: DevTenant.McpClientId);

        Assert.Equal(HttpStatusCode.BadRequest, token.Status);
        Assert.Null(token.AccessToken);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("plain")]
    public async Task A_public_client_gets_no_code_without_an_S256_challenge(string? method)
    {
        // [SCENARIO] Platform tab: the web app and MCP clients use code + PKCE, S256 only. A request without a
        // challenge, or with "plain", must not yield a code at all.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var request = IdentityTestHost.WebRequest("openid customer.write");
        if (method is null)
        {
            request = request with { Proof = null };
        }
        else
        {
            // RFC 7636: with "plain" the challenge is the verifier itself.
            var verifier = Pkce.Create().Verifier;
            request = request with { Proof = new Pkce(verifier, verifier), ChallengeMethod = method };
        }

        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, DevTenant.Admin);

        Assert.Null(outcome.Code);
        Assert.True(
            outcome.Error == "invalid_request" || outcome.Status == HttpStatusCode.BadRequest,
            $"The request must be refused as invalid; got {outcome}");
    }

    [Fact]
    public async Task An_unregistered_redirect_uri_gets_no_code_and_no_redirect()
    {
        // [SCENARIO] Redirecting a code (or even an error) to an unregistered URI is how codes get stolen.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var request = new AuthorizeRequest(DevTenant.WebClientId, new Uri("https://evil.example/signin-callback"), "openid customer.write");

        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, DevTenant.Admin);

        Assert.Null(outcome.Code);
        Assert.False(
            outcome.Location is not null && string.Equals(outcome.Location.Host, "evil.example", StringComparison.OrdinalIgnoreCase),
            $"The server must not redirect to an unregistered URI; got {outcome}");
    }

    [Fact]
    public async Task Signing_in_as_an_unknown_user_is_refused_and_leaves_no_session()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = new TestBrowser(host.Client);
        var request = IdentityTestHost.WebRequest("openid customer.write");
        var form = await OAuthFlow.SignInFormAsync(browser, await OAuthFlow.ChallengeAsync(browser, request));

        using (var response = await browser.PostFormAsync(form.Action, form.With("user", "mallory@dev").Fields))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        // Still no session: the authorization request goes to the sign-in page again.
        _ = await OAuthFlow.ChallengeAsync(browser, request);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("forged")]
    public async Task Signing_in_without_a_valid_antiforgery_token_is_refused_and_leaves_no_session(string token)
    {
        // [SCENARIO] Without antiforgery another site could sign a visitor in as admin@dev (login CSRF).
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = new TestBrowser(host.Client);
        var request = IdentityTestHost.WebRequest("openid customer.write");
        var form = (await OAuthFlow.SignInFormAsync(browser, await OAuthFlow.ChallengeAsync(browser, request))).With("user", DevTenant.Admin);
        form = token == "missing" ? form.Without(OAuthFlow.AntiforgeryField) : form.With(OAuthFlow.AntiforgeryField, "forged-" + Guid.NewGuid().ToString("N"));

        using (var response = await browser.PostFormAsync(form.Action, form.Fields))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        _ = await OAuthFlow.ChallengeAsync(browser, request);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\t/evil.example")]
    public async Task Signing_in_with_a_return_url_to_another_site_is_refused(string destination)
    {
        // [SCENARIO] An open redirect after sign-in lets a phishing link land the person on a fake page that
        // looks like it came from us; "//host" is the classic bypass of a naive "starts with /" check, and
        // "/<tab>/host" is the bypass of a check that forgets browsers strip control characters.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = new TestBrowser(host.Client);
        var form = await OAuthFlow.SignInFormAsync(browser, await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest("openid customer.write")));

        using var response = await browser.PostFormAsync(form.Action, form.With("user", DevTenant.Admin).With("returnUrl", destination).Fields);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(OAuthFlow.LocationOf(response));
    }

    private static async Task<string> CodeAsync(IdentityTestHost host, AuthorizeRequest request, string user)
    {
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, user);
        return outcome.Code ?? throw new InvalidOperationException($"Expected an authorization code for {user}; got {outcome}");
    }

    private static List<string> Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString() ?? "").ToList();
}
