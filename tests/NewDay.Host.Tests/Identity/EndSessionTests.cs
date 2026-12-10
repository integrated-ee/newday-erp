using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec form-usability F3–F5 (#235): the token service has an OIDC end-session endpoint, so Sign out in the
/// web app ends the server session too. Before this, oidc-client-ts failed with "No end session endpoint" and
/// the person still looked signed in; on a shared computer the next person could sign in without a password
/// prompt because the server's session cookie was still there. Needs Docker.
/// </summary>
public sealed class EndSessionTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scope = "openid offline_access customer.write";

    /// <summary>The web app's site root: where it asks to come back to after sign-out.</summary>
    private static readonly Uri WebRoot = new(DevTenant.WebRedirectUri, "/");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task F3_discovery_names_the_end_session_endpoint()
    {
        // [SCENARIO] F3: oidc-client-ts finds the endpoint through discovery; without it signoutRedirect throws.
        await using var host = await IdentityTestHost.StartAsync(postgres);

        using var response = await host.GetAsync("/.well-known/openid-configuration", accessToken: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        Assert.True(
            document.RootElement.TryGetProperty("end_session_endpoint", out var endpoint),
            "Discovery must publish end_session_endpoint, or the web app cannot end the server session.");
        Assert.Equal("http://localhost" + IdentityPaths.EndSession, endpoint.GetString());
    }

    [Fact]
    public async Task F4_ending_the_session_returns_to_the_web_app_and_the_next_sign_in_asks_again()
    {
        // [SCENARIO] F4: the browser that signed in has the token service's session cookie. Ending the session
        // redirects back to the web app's root with the state, and the next authorization request from the
        // same browser is sent to the sign-in page instead of getting a code silently.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = new TestBrowser(host.Client);
        var idToken = await SignInAsync(host, browser);

        // Signed in: a second authorization request gets a code without the sign-in page.
        var silent = await OAuthFlow.AuthorizeAsync(browser, IdentityTestHost.WebRequest(Scope), signInAs: null);
        Assert.True(silent.Code is not null, $"Precondition: the browser has a server session; got {silent}");

        using (var response = await browser.GetAsync(EndSessionUrl(idToken, WebRoot.AbsoluteUri, "s1")))
        {
            var location = OAuthFlow.LocationOf(response);
            Assert.True(location is not null, $"End session must redirect back; got {response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
            Assert.Equal(WebRoot.GetLeftPart(UriPartial.Path), location!.GetLeftPart(UriPartial.Path));
            Assert.Equal("s1", QueryHelpers.ParseQuery(location.Query)["state"].ToString());
        }

        // The server session is gone: the next authorization request goes to the sign-in page.
        _ = await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(Scope));
    }

    [Fact]
    public async Task F4_the_vite_dev_origin_is_an_allowed_post_logout_redirect()
    {
        // [SCENARIO] F4: `npm run dev` serves the web app on 5173 (ADR 0004 item 12); its root must be allowed
        // as well, like its /signin-callback is allowed as a redirect URI.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = new TestBrowser(host.Client);
        var idToken = await SignInAsync(host, browser);

        using var response = await browser.GetAsync(EndSessionUrl(idToken, "http://localhost:5173/", state: null));

        var location = OAuthFlow.LocationOf(response);
        Assert.True(location is not null, $"End session must redirect back to the dev origin; got {response.StatusCode}");
        Assert.Equal("http://localhost:5173/", location!.GetLeftPart(UriPartial.Path));
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    public async Task F5_an_unregistered_post_logout_redirect_is_refused_and_not_followed(string destination)
    {
        // [SCENARIO] F5: an end-session URL that sends the person to any site is an open redirect (a phishing
        // link that starts on our domain).
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = new TestBrowser(host.Client);
        var idToken = await SignInAsync(host, browser);

        using var response = await browser.GetAsync(EndSessionUrl(idToken, destination, "s1"));

        var location = OAuthFlow.LocationOf(response);
        Assert.False(
            location is not null && location.Host.Contains("evil.example", StringComparison.OrdinalIgnoreCase),
            $"End session must never redirect to an unregistered URI; got {response.StatusCode} to {location}");
        Assert.True((int)response.StatusCode >= 400, $"An unregistered post_logout_redirect_uri must be refused; got {response.StatusCode}");
    }

    /// <summary>Signs in through the browser (keeping the server session cookie) and returns the id token.</summary>
    private static async Task<string> SignInAsync(IdentityTestHost host, TestBrowser browser)
    {
        var request = IdentityTestHost.WebRequest(Scope);
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Accountant);
        var code = outcome.Code ?? throw new InvalidOperationException($"Expected a code; got {outcome}");
        var token = await OAuthFlow.RedeemCodeAsync(host.Client, request, code);
        Assert.True(browser.HasCookies, "Signing in must leave a server session cookie in the browser.");
        return token.IdToken ?? throw new InvalidOperationException($"The openid scope must yield an id token: {token.Body}");
    }

    private static string EndSessionUrl(string idToken, string postLogoutRedirectUri, string? state)
    {
        var query = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["id_token_hint"] = idToken,
            ["post_logout_redirect_uri"] = postLogoutRedirectUri,
        };
        if (state is not null)
        {
            query["state"] = state;
        }

        return QueryHelpers.AddQueryString(IdentityPaths.EndSession, query);
    }
}
