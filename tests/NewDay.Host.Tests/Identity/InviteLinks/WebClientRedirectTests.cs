using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using OpenIddict.Abstractions;

namespace NewDay.Host.Tests.Identity.InviteLinks;

/// <summary>
/// docs/specs/platform-hooks-invites.md Q33 (review of #284): the link endpoint trusts the web app's client id, so a
/// local process must not be able to run the code flow as <c>newday-web</c>. Outside Development and Testing a
/// configured http loopback redirect URI for the web app refuses to start; Development keeps it. Needs Docker.
/// </summary>
public sealed class WebClientRedirectTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Loopback = "http://localhost:5173/signin-callback";
    private const string Https = "https://app.newdayerp.example/signin-callback";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string[] Args(string uri) => [.. TestKeys.A.ToArgs(), $"--Identity:WebRedirectUris:0={uri}"];

    private async Task<InvalidOperationException> StartupErrorAsync(FakeEntra fake, string environment, string uri)
    {
        try
        {
            await using var host = await EntraHost.StartAsync(postgres, fake, extraArgs: Args(uri), environment: environment);
        }
        catch (InvalidOperationException e)
        {
            return e;
        }

        Assert.Fail($"{environment} must refuse to start with the web redirect URI {uri}.");
        throw new InvalidOperationException("unreachable");
    }

    private static async Task<string[]> WebRedirectUrisAsync(EntraHost host)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var application = await applications.FindByClientIdAsync(DevTenant.WebClientId, Ct) ?? throw new InvalidOperationException("newday-web must be registered");
        return [.. await applications.GetRedirectUrisAsync(application, Ct)];
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Q33_outside_development_a_loopback_web_redirect_uri_refuses_to_start(string environment)
    {
        using var fake = new FakeEntra();

        var error = await StartupErrorAsync(fake, environment, Loopback);

        Assert.Contains("Identity:WebRedirectUris", error.Message, StringComparison.Ordinal);
        Assert.Contains(Loopback, error.Message, StringComparison.Ordinal);

        // The same environment starts with an https redirect URI: the refusal is about the loopback URI only.
        await using var host = await EntraHost.StartAsync(postgres, fake, extraArgs: Args(Https), environment: environment);
        var uris = await WebRedirectUrisAsync(host);
        Assert.Contains(Https, uris);
        Assert.DoesNotContain(uris, u => new Uri(u).IsLoopback);
    }

    [Fact]
    public async Task Q33_development_keeps_a_loopback_web_redirect_uri_and_signs_in_through_it()
    {
        await using var host = await EntraHost.StartAsync(postgres, fake: null, extraArgs: Args(Loopback), environment: "Development");

        Assert.Contains(Loopback, await WebRedirectUrisAsync(host));
        var request = IdentityTestHost.WebRequest("openid") with { RedirectUri = new Uri(Loopback) };
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, DevTenant.Admin, consent: null);
        Assert.True(outcome.Code is not null, $"Development must sign the web app in through {Loopback}; got {outcome}");
    }
}
