using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec I58 and I44 (10 Nov, local-first): the host's own fake Entra ID (<see cref="FakeEntraOptions"/>), turned
/// on by settings alone, so a laptop signs in "with Microsoft" without Azure. Multi-tenant like Entra: an issuer
/// per directory, <c>tid</c> and <c>oid</c> in the token. Development and Testing only. Needs Docker.
/// </summary>
public sealed partial class LocalFakeEntraTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string WebScopes = "openid customer.write sales.post";

    private static readonly Guid Contoso = new("c1000000-0000-4000-8000-0000000000c1");
    private static readonly Guid Fabrikam = new("f1000000-0000-4000-8000-0000000000f1");
    private static readonly Guid MariOid = new("0a1d0000-0000-4000-8000-00000000a001");
    private static readonly Guid LeftOid = new("0a1d0000-0000-4000-8000-00000000a002");
    private static readonly Guid JaanOid = new("0a1d0000-0000-4000-8000-00000000b001");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The fake with two directories: Contoso (Mari with MFA, a disabled leaver) and Fabrikam (Jaan).</summary>
    private static string[] FakeArgs() =>
    [
        "--Identity:Entra:Fake:Enabled=true",
        $"--Identity:Entra:Fake:Tenants:0:Id={Contoso:D}",
        "--Identity:Entra:Fake:Tenants:0:Name=Contoso (local)",
        $"--Identity:Entra:Fake:Tenants:0:Users:0:ObjectId={MariOid:D}",
        "--Identity:Entra:Fake:Tenants:0:Users:0:Email=mari@contoso.test",
        "--Identity:Entra:Fake:Tenants:0:Users:0:Name=Mari Maasikas",
        "--Identity:Entra:Fake:Tenants:0:Users:0:Amr:0=pwd",
        "--Identity:Entra:Fake:Tenants:0:Users:0:Amr:1=mfa",
        $"--Identity:Entra:Fake:Tenants:0:Users:1:ObjectId={LeftOid:D}",
        "--Identity:Entra:Fake:Tenants:0:Users:1:Email=left@contoso.test",
        "--Identity:Entra:Fake:Tenants:0:Users:1:Name=Left Already",
        "--Identity:Entra:Fake:Tenants:0:Users:1:Disabled=true",
        $"--Identity:Entra:Fake:Tenants:1:Id={Fabrikam:D}",
        "--Identity:Entra:Fake:Tenants:1:Name=Fabrikam (local)",
        $"--Identity:Entra:Fake:Tenants:1:Users:0:ObjectId={JaanOid:D}",
        "--Identity:Entra:Fake:Tenants:1:Users:0:Email=jaan@fabrikam.test",
        "--Identity:Entra:Fake:Tenants:1:Users:0:Name=Jaan Tamm",
    ];

    private static Task<EntraHost> StartAsync(Postgres postgres) => EntraHost.StartAsync(postgres, fake: null, extraArgs: FakeArgs());

    private static async Task<JsonNode> DiscoveryAsync(EntraHost host, string directory)
    {
        using var response = await host.GetAsync($"{IdentityPaths.FakeEntra}/{directory}/v2.0/.well-known/openid-configuration", null);
        var body = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"The fake must publish discovery for {directory}; got {response.StatusCode}: {body}");
        return JsonNode.Parse(body) ?? throw new InvalidOperationException("Empty discovery document.");
    }

    [Fact]
    public async Task I58_the_fake_publishes_an_issuer_per_directory_and_the_template_for_organizations()
    {
        await using var host = await StartAsync(postgres);

        var contoso = await DiscoveryAsync(host, Contoso.ToString("D"));
        var fabrikam = await DiscoveryAsync(host, Fabrikam.ToString("D"));
        var organizations = await DiscoveryAsync(host, "organizations");

        Assert.EndsWith($"{IdentityPaths.FakeEntra}/{Contoso:D}/v2.0", contoso["issuer"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.EndsWith($"{IdentityPaths.FakeEntra}/{Fabrikam:D}/v2.0", fabrikam["issuer"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.EndsWith($"{IdentityPaths.FakeEntra}/{{tenantid}}/v2.0", organizations["issuer"]!.GetValue<string>(), StringComparison.Ordinal);
        foreach (var endpoint in new[] { "authorization_endpoint", "token_endpoint", "jwks_uri" })
        {
            Assert.Contains(IdentityPaths.FakeEntra + "/", organizations[endpoint]?.GetValue<string>() ?? "", StringComparison.Ordinal);
        }

        using var unknown = await host.GetAsync($"{IdentityPaths.FakeEntra}/{Guid.NewGuid():D}/v2.0/.well-known/openid-configuration", null);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task I58_an_invited_person_signs_in_through_the_fakes_page_with_her_directory_issuer_oid_and_amr()
    {
        await using var host = await StartAsync(postgres);
        await host.GivenAsync(EntraHost.Invite("mari@contoso.test", [new RoleGrant("Accountant", [DevTenant.DemoCompanyId])]));
        var request = IdentityTestHost.WebRequest(WebScopes);
        var browser = new TestBrowser(host.Client);

        var walk = await WalkAsync(browser, request.Url(), pick: "mari@contoso.test");

        var code = EntraFlow.CodeOf(walk) ?? throw new InvalidOperationException($"Mari must get a code through the local fake; got {walk}");
        var token = await OAuthFlow.RedeemCodeAsync(host.Client, request, code);
        var me = await host.MeAsync(token.RequireAccessToken());
        Assert.Equal(DevTenant.TenantId, me.Tenant);
        Assert.Equal(["pwd", "mfa"], me.AuthenticationMethods ?? []);
        var person = await host.ReadStoreAsync(db => Task.FromResult(db.Persons.Single(p => p.Id == Guid.Parse(me.Subject))));
        Assert.EndsWith($"{IdentityPaths.FakeEntra}/{Contoso:D}/v2.0", person.Issuer, StringComparison.Ordinal);
        Assert.Equal(MariOid.ToString("D"), person.Subject);
    }

    [Fact]
    public async Task I58_a_disabled_user_of_the_fake_is_refused_as_Entra_would()
    {
        await using var host = await StartAsync(postgres);
        await host.GivenAsync(EntraHost.Invite("left@contoso.test", [new RoleGrant("Accountant", [DevTenant.DemoCompanyId])]));
        var browser = new TestBrowser(host.Client);

        var walk = await WalkAsync(browser, IdentityTestHost.WebRequest(WebScopes).Url(), pick: "left@contoso.test");

        Assert.True(walk.Status == HttpStatusCode.Forbidden && walk.Location is null, $"A disabled account must end on a 403 page; got {walk}");
        Assert.Contains(IdentityErrors.ProviderRefused, walk.Body, StringComparison.Ordinal);
        Assert.Empty(await host.ReadStoreAsync(db => Task.FromResult(db.Persons.Where(p => p.Subject == LeftOid.ToString("D")).ToList())));
        await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(WebScopes));
    }

    [Fact]
    public async Task I58_AllowedTenants_narrows_the_fakes_directories()
    {
        await using var host = await EntraHost.StartAsync(postgres, fake: null, extraArgs: [.. FakeArgs(), $"--Identity:Entra:AllowedTenants:0={Contoso:D}"]);
        await host.GivenAsync(EntraHost.Invite("jaan@fabrikam.test", [new RoleGrant("Accountant", [DevTenant.DemoCompanyId])]));

        var walk = await WalkAsync(new TestBrowser(host.Client), IdentityTestHost.WebRequest(WebScopes).Url(), pick: "jaan@fabrikam.test");

        Assert.True(walk.Status == HttpStatusCode.Forbidden, $"A directory outside AllowedTenants must be refused; got {walk}");
        Assert.Contains(IdentityErrors.UnknownTenant, walk.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public async Task I44_the_fake_outside_Development_and_Testing_refuses_to_start(string environment)
    {
        string[] args =
        [
            $"--environment={environment}",
            $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}",
            .. TestKeys.A.ToArgs(),
            .. FakeArgs(),
        ];

        var error = await StartupErrorAsync(args);

        Assert.Contains("Identity:Entra:Fake", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task I44_Entra_without_AllowedTenants_refuses_to_start()
    {
        using var fake = new FakeEntra();
        string[] args =
        [
            "--environment=Testing",
            $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}",
            .. EntraHost.EntraArgs(fake).Where(a => !a.StartsWith("--Identity:Entra:AllowedTenants", StringComparison.Ordinal)),
        ];

        var error = await StartupErrorAsync(args);

        Assert.Contains("Identity:Entra:AllowedTenants", error.Message, StringComparison.Ordinal);
    }

    // ---- helpers ------------------------------------------------------------------------------------------

    /// <summary>
    /// The browser through the token service and the local fake, all on this server: follows redirects, clicks
    /// "Sign in with Microsoft" once, picks the user whose email is <paramref name="pick"/> on the fake's page, and
    /// posts a <c>form_post</c> answer back. Stops at another page or a redirect off this server.
    /// </summary>
    private static async Task<EntraWalk> WalkAsync(TestBrowser browser, string url, string pick)
    {
        var response = await browser.GetAsync(url);
        bool clicked = false, picked = false, posted = false;
        for (var step = 0; step < 30; step++)
        {
            using var current = response;
            var location = OAuthFlow.LocationOf(current);
            if (location is not null)
            {
                if (location.Host == "localhost" && location.IsDefaultPort)
                {
                    response = await browser.GetAsync(location.PathAndQuery);
                    continue;
                }

                return new EntraWalk(current.StatusCode, location, await current.Content.ReadAsStringAsync(Ct), picked ? 1 : 0);
            }

            var html = await current.Content.ReadAsStringAsync(Ct);
            if (current.StatusCode == HttpStatusCode.OK)
            {
                if (!clicked && EntraFlow.MicrosoftSignIn(html) is { } start)
                {
                    clicked = true;
                    response = start.Fields is null ? await browser.GetAsync(start.Url) : await browser.PostFormAsync(start.Url, start.Fields);
                    continue;
                }

                if (!picked && FormContaining(html, pick) is { } choice)
                {
                    picked = true;
                    response = await browser.PostFormAsync(choice.Action, choice.Fields);
                    continue;
                }

                if (!posted && FormTo(html, IdentityPaths.EntraCallback) is { } answer)
                {
                    posted = true;
                    response = await browser.PostFormAsync(answer.Action, answer.Fields);
                    continue;
                }
            }

            return new EntraWalk(current.StatusCode, null, html, picked ? 1 : 0);
        }

        throw new InvalidOperationException("The sign-in did not end within 30 steps.");
    }

    private static (string Action, IReadOnlyList<KeyValuePair<string, string>> Fields)? FormContaining(string html, string text)
    {
        foreach (Match form in FormBlock().Matches(html))
        {
            if (form.Value.Contains(text, StringComparison.OrdinalIgnoreCase) && Html.FormAction(form.Value) is { } action)
            {
                return (WebUtility.HtmlDecode(action), Html.HiddenInputs(form.Value));
            }
        }

        return null;
    }

    private static (string Action, IReadOnlyList<KeyValuePair<string, string>> Fields)? FormTo(string html, string path)
    {
        foreach (Match form in FormBlock().Matches(html))
        {
            if (Html.FormAction(form.Value) is { } action && WebUtility.HtmlDecode(action).Contains(path, StringComparison.Ordinal))
            {
                var target = WebUtility.HtmlDecode(action);
                return (Uri.TryCreate(target, UriKind.Absolute, out var absolute) ? absolute.PathAndQuery : target, Html.HiddenInputs(form.Value));
            }
        }

        return null;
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

    [GeneratedRegex(@"<form\b.*?</form>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex FormBlock();
}
