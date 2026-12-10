using System.Net;
using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Logout CSRF (review of #235): an end-session request without <c>id_token_hint</c> can come from any page (an
/// image or a link on another site). It must not end the session by itself; it asks, and only the person's own
/// confirmation (with this server's antiforgery token) signs out. Needs Docker.
/// </summary>
public sealed class EndSessionConfirmTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scope = "openid offline_access customer.write";
    private const string Root = "http://localhost:5180/";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Url => $"{IdentityPaths.EndSession}?post_logout_redirect_uri={Uri.EscapeDataString(Root)}&state=s1";

    [Fact]
    public async Task Without_an_id_token_hint_the_session_stays_and_a_question_is_shown()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = await SignedInBrowserAsync(host);

        using var response = await browser.GetAsync(Url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Sign out of New Day?", page, StringComparison.Ordinal);
        var silent = await OAuthFlow.AuthorizeAsync(browser, IdentityTestHost.WebRequest(Scope), signInAs: null);
        Assert.True(silent.Code is not null, $"A request without id_token_hint must not end the session; got {silent}");
    }

    [Fact]
    public async Task Confirming_the_question_signs_out_and_returns_to_the_web_app()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = await SignedInBrowserAsync(host);
        using var question = await browser.GetAsync(Url);
        var page = await question.Content.ReadAsStringAsync(Ct);
        var form = new FormPost(Html.FormAction(page) ?? IdentityPaths.EndSession, Html.HiddenInputs(page)).With("decision", "signout");

        using var response = await browser.PostFormAsync(form.Action, form.Fields);

        var location = OAuthFlow.LocationOf(response);
        Assert.True(location is not null, $"Sign out must redirect back; got {response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(Root, location!.GetLeftPart(UriPartial.Path));
        _ = await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(Scope));
    }

    [Fact]
    public async Task A_confirmation_without_the_antiforgery_token_is_refused_and_the_session_stays()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = await SignedInBrowserAsync(host);
        using var question = await browser.GetAsync(Url);
        var page = await question.Content.ReadAsStringAsync(Ct);
        var form = new FormPost(Html.FormAction(page) ?? IdentityPaths.EndSession, Html.HiddenInputs(page))
            .With("decision", "signout")
            .Without(OAuthFlow.AntiforgeryField);

        using var response = await browser.PostFormAsync(form.Action, form.Fields);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var silent = await OAuthFlow.AuthorizeAsync(browser, IdentityTestHost.WebRequest(Scope), signInAs: null);
        Assert.True(silent.Code is not null, $"A forged confirmation must not end the session; got {silent}");
    }

    private static async Task<TestBrowser> SignedInBrowserAsync(IdentityTestHost host)
    {
        var browser = new TestBrowser(host.Client);
        var outcome = await OAuthFlow.AuthorizeAsync(browser, IdentityTestHost.WebRequest(Scope), DevTenant.Accountant);
        Assert.True(outcome.Code is not null, $"Precondition: signed in; got {outcome}");
        return browser;
    }
}
