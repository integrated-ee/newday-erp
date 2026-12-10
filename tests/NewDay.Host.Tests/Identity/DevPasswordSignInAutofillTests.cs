using System.Net;
using System.Text.RegularExpressions;
using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/ui-permissions.md U78 (#217): the business forms turn password managers off, the sign-in page must
/// not. Its user and password fields keep the hints password managers rely on, and it carries none of the ignore
/// attributes the shared web widgets use. Needs Docker.
/// </summary>
public sealed partial class DevPasswordSignInTests
{
    [Fact]
    public async Task U78_the_sign_in_page_keeps_working_with_password_managers()
    {
        await using var host = await StartStagingAsync();
        var browser = new TestBrowser(host.Client);
        var signInUrl = await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(Scope));

        using var page = await browser.GetAsync(signInUrl);
        var html = await page.Content.ReadAsStringAsync(Ct);

        IdentityTestHost.ExpectStatus(page.StatusCode, HttpStatusCode.OK, $"The password sign-in page must load; got {page.StatusCode}: {html}");
        Assert.Matches(InputWith("user", "username"), html);
        Assert.Matches(InputWith("password", "current-password"), html);
        foreach (var attribute in new[] { "data-lpignore", "data-1p-ignore", "data-bwignore", "data-form-type", "autocomplete=\"off\"" })
        {
            Assert.DoesNotContain(attribute, html, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Spec U85 (#217): the web app hides LastPass's injected icon and popup with one rule in its own stylesheet. The
    /// sign-in page is served by the API host with its own inline style and links no external stylesheet (so not the web
    /// app's bundled one), and nothing on it hides LastPass's elements.
    /// </summary>
    [Fact]
    public async Task U85_the_sign_in_page_does_not_hide_LastPass()
    {
        await using var host = await StartStagingAsync();
        var browser = new TestBrowser(host.Client);
        var signInUrl = await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(Scope));

        using var page = await browser.GetAsync(signInUrl);
        var html = await page.Content.ReadAsStringAsync(Ct);

        IdentityTestHost.ExpectStatus(page.StatusCode, HttpStatusCode.OK, $"The password sign-in page must load; got {page.StatusCode}: {html}");
        Assert.Matches(InputWith("password", "current-password"), html);
        Assert.DoesNotContain("data-lastpass", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(new Regex(@"<link(?=[^>]*\brel\s*=\s*[""']?stylesheet\b)[^>]*>", RegexOptions.IgnoreCase), html);
    }

    /// <summary>An input named <paramref name="name"/> whose autocomplete is <paramref name="autocomplete"/>, attributes in any order.</summary>
    private static Regex InputWith(string name, string autocomplete) => new(
        $"<input(?=[^>]*\\bname=\"{Regex.Escape(name)}\")(?=[^>]*\\bautocomplete=\"{Regex.Escape(autocomplete)}\")[^>]*>",
        RegexOptions.IgnoreCase);
}
