using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Review of #215 (new tests; spec docs/specs/slice-3/bank.md B98 and the orchestrator's step-up decision): the sign-in
/// time reaches a person's tokens only, survives a refresh unchanged, and with Entra it is Entra's own <c>auth_time</c> from
/// the validated ID token; a step-up asks Entra for <c>prompt=login</c> and <c>max_age=0</c>. Needs Docker.
/// </summary>
public sealed class StepUpSignInTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string PersonScopes = "openid offline_access customer.write sales.post";

    private const string AgentScopes = "openid offline_access customer.write sales.post";

    private const string Mari = "mari@contoso.test";

    private static readonly RoleGrant AccountantOfDemo = new("Accountant", [DevTenant.DemoCompanyId]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_persons_token_carries_the_sign_in_time_and_an_agents_token_carries_none()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var before = DateTimeOffset.UtcNow.AddSeconds(-2);

        var person = await host.MeAsync((await host.SignInWebAsync(DevTenant.Accountant, PersonScopes)).RequireAccessToken());
        var agent = await host.MeAsync((await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken());

        Assert.Equal(ActorKind.Person, person.Kind);
        Assert.InRange(person.SignedInAt ?? DateTimeOffset.MinValue, before, DateTimeOffset.UtcNow.AddSeconds(2));
        Assert.Equal(ActorKind.Agent, agent.Kind);
        Assert.Null(agent.SignedInAt);
    }

    [Fact]
    public async Task A_refresh_keeps_the_original_sign_in_time()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, PersonScopes);
        var signedInAt = (await host.MeAsync(token.RequireAccessToken())).SignedInAt;
        Assert.NotNull(signedInAt);

        // auth_time has whole seconds: wait past the next one, so a refresh that stamped "now" would show.
        await Task.Delay(TimeSpan.FromMilliseconds(1100), Ct);
        var refreshed = await OAuthFlow.RefreshAsync(host.Client, DevTenant.WebClientId, token.RefreshToken ?? throw new InvalidOperationException("No refresh token."));

        Assert.Equal(signedInAt, (await host.MeAsync(refreshed.RequireAccessToken())).SignedInAt);
    }

    [Fact]
    public async Task With_Entra_the_sign_in_time_is_the_id_tokens_auth_time_and_a_step_up_asks_for_a_fresh_sign_in()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo]));
        var browser = new TestBrowser(host.Client);
        var earlier = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(-3).ToUnixTimeSeconds());
        var mari = new EntraUser(Mari) { AuthTime = earlier };

        var first = await host.SignInWebWithEntraAsync(fake, mari, PersonScopes, browser);

        Assert.Equal(earlier, (await host.MeAsync(first.RequireAccessToken())).SignedInAt);

        // Step-up: the web app asks again with prompt=login; the token service sends the person to Entra with
        // prompt=login and max_age=0, and Entra's new auth_time is the one that counts.
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var request = IdentityTestHost.WebRequest(PersonScopes) with { Prompt = "login" };
        var outcome = await EntraFlow.AuthorizeAsync(browser, fake, request, mari with { AuthTime = now });
        var stepped = await OAuthFlow.RedeemCodeAsync(host.Client, request, outcome.Code ?? throw new InvalidOperationException($"No code after step-up: {outcome}"));

        Assert.Equal("login", fake.LastAuthorizeQuery.GetValueOrDefault("prompt"));
        Assert.Equal("0", fake.LastAuthorizeQuery.GetValueOrDefault("max_age"));
        Assert.Equal(now, (await host.MeAsync(stepped.RequireAccessToken())).SignedInAt);
    }

    [Fact]
    public async Task With_Entra_an_id_token_without_auth_time_gives_no_sign_in_time()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo]));

        var token = await host.SignInWebWithEntraAsync(fake, new EntraUser(Mari), PersonScopes);

        Assert.Null((await host.MeAsync(token.RequireAccessToken())).SignedInAt);
    }
}
