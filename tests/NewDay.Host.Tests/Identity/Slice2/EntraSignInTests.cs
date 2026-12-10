using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// #46, spec sections 7 and 8: Entra ID as the token service's upstream provider, just-in-time provisioning
/// for invited people only, the invite link, issuer validation per Entra tenant, client authentication, the
/// startup guards, and the provider's MFA proof (<c>amr</c>) in our tokens and the audit trail. Against an
/// in-process fake Entra (<see cref="FakeEntra"/>); never real Entra. Needs Docker.
/// </summary>
public sealed class EntraSignInTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string WebScopes = "openid customer.write sales.post";
    private const string Mari = "mari@contoso.test";

    private static readonly RoleGrant AccountantOfDemo = new("Accountant", [DevTenant.DemoCompanyId]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> SignInPageAsync(HttpClient client, AuthorizeRequest? request = null)
    {
        var browser = new TestBrowser(client);
        var signInUrl = await OAuthFlow.ChallengeAsync(browser, request ?? IdentityTestHost.WebRequest(WebScopes));
        using var page = await browser.GetAsync(signInUrl);
        var html = await page.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(page.StatusCode, HttpStatusCode.OK, $"The sign-in page must load; got {page.StatusCode}: {html}");
        return html;
    }

    // ---- I35: the sign-in page ------------------------------------------------------------------------

    [Fact]
    public async Task I35_with_Entra_configured_the_sign_in_page_offers_Sign_in_with_Microsoft()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);

        Assert.True(EntraFlow.OffersMicrosoft(await SignInPageAsync(host.Client)), "The page must offer 'Sign in with Microsoft'");
    }

    [Fact]
    public async Task I35_without_Entra_there_is_no_Microsoft_sign_in()
    {
        await using var host = await EntraHost.StartAsync(postgres, fake: null);

        Assert.False(EntraFlow.OffersMicrosoft(await SignInPageAsync(host.Client)), "No Entra, no 'Sign in with Microsoft'");
    }

    [Fact]
    public async Task I35_the_dev_environment_offers_Microsoft_and_the_dev_password_together()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(
            postgres, fake.Entra, extraArgs: [.. TestKeys.A.ToArgs(), "--Identity:DevPasswordSignIn=true"], environment: "Staging");

        var html = await SignInPageAsync(host.Client);
        Assert.True(EntraFlow.OffersMicrosoft(html), "Staging with Entra must offer 'Sign in with Microsoft'");
        Assert.Contains(PasswordFlow.Inputs(html), i => i.Type == "password");
    }

    // ---- I36 to I40: provisioning by invitation -------------------------------------------------------

    [Fact]
    public async Task I36_an_invited_person_signs_in_with_Entra_and_becomes_a_member_with_the_invited_roles()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        var mari = new EntraUser("Mari@Contoso.test");

        var token = await host.SignInWebWithEntraAsync(fake.Entra, mari, WebScopes);

        var me = await host.MeAsync(token.RequireAccessToken());
        Assert.Equal(ActorKind.Person, me.Kind);
        Assert.Equal(DevTenant.TenantId, me.Tenant);
        Assert.Equal([DevTenant.DemoCompanyId], me.Companies);
        Assert.Contains(NewDayScopes.CustomerWrite, token.Scopes);

        // The person is keyed by issuer and oid, never by email.
        var person = Assert.Single(await host.PersonsAsync(mari.Issuer, mari.ObjectId.ToString("D")));
        Assert.Equal(me.Subject, person.Id.ToString("D"));
        Assert.NotEqual(DevTenant.AdminPersonId, person.Id);
        Assert.NotEqual(DevTenant.AccountantPersonId, person.Id);

        var identity = new LinkedIdentity(mari.Issuer, mari.ObjectId.ToString("D"));
        Assert.Equal(
            KernelJson.Canonical(new MembershipState(person.Id, Mari, "Mari Maasikas", MemberStatus.Active, identity, [AccountantOfDemo], invitation)),
            KernelJson.Canonical(await host.StateAsync<MembershipState>(IdentityStreams.Membership(person.Id))));
        var accepted = await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)) ?? throw new InvalidOperationException("The invitation must exist");
        Assert.Equal((InvitationStatus.Accepted, person.Id, identity, EntraHost.Today), (accepted.Status, accepted.PersonId!.Value, accepted.Identity!, accepted.AcceptedOn!.Value));
    }

    [Fact]
    public async Task I36_email_verified_from_the_provider_counts_as_verified_too()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo]));

        var token = await host.SignInWebWithEntraAsync(fake.Entra, new EntraUser(Mari) { EmailDomainVerified = false, EmailVerified = true }, WebScopes);

        Assert.Equal(DevTenant.TenantId, (await host.MeAsync(token.RequireAccessToken())).Tenant);
    }

    [Fact]
    public async Task I37_signing_in_again_finds_the_same_person_and_changes_nothing()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        var mari = new EntraUser(Mari);
        var first = await host.MeAsync((await host.SignInWebWithEntraAsync(fake.Entra, mari, WebScopes)).RequireAccessToken());
        var person = Guid.Parse(first.Subject);
        var membershipVersions = (await host.VersionsAsync(IdentityStreams.Membership(person))).Count;
        var invitationVersions = (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count;

        var second = await host.MeAsync((await host.SignInWebWithEntraAsync(fake.Entra, mari, WebScopes)).RequireAccessToken());

        Assert.Equal(first.Subject, second.Subject);
        Assert.Single(await host.PersonsAsync(mari.Issuer, mari.ObjectId.ToString("D")));
        Assert.Equal(membershipVersions, (await host.VersionsAsync(IdentityStreams.Membership(person))).Count);
        Assert.Equal(invitationVersions, (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count);
    }

    [Fact]
    public async Task I38_an_Entra_user_without_an_invitation_is_refused_with_a_clear_page_and_gets_no_session()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        var nobody = new EntraUser("nobody@contoso.test", "No Body");
        var browser = new TestBrowser(host.Client);

        var walk = await EntraFlow.WalkAsync(browser, fake.Entra, IdentityTestHost.WebRequest(WebScopes).Url(), nobody);

        Assert.True(walk.Status == HttpStatusCode.Forbidden && walk.Location is null, $"An uninvited user must end on a 403 page; got {walk}");
        Assert.Contains(IdentityErrors.NotInvited, walk.Body, StringComparison.Ordinal);
        Assert.Contains("nobody@contoso.test", walk.Body, StringComparison.Ordinal);
        Assert.Contains("<html", walk.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await host.PersonsAsync(nobody.Issuer, nobody.ObjectId.ToString("D")));

        // No sign-in session: the next authorization request goes back to the sign-in page.
        await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(WebScopes));
    }

    [Fact]
    public async Task I39_an_unverified_email_does_not_match_an_invitation()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        var mari = new EntraUser(Mari) { EmailDomainVerified = false };

        var walk = await EntraFlow.WalkAsync(new TestBrowser(host.Client), fake.Entra, IdentityTestHost.WebRequest(WebScopes).Url(), mari);

        Assert.True(walk.Status == HttpStatusCode.Forbidden, $"An unverified email must not get in; got {walk}");
        Assert.Contains(IdentityErrors.NotInvited, walk.Body, StringComparison.Ordinal);
        Assert.Equal(InvitationStatus.Pending, (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.Status);
        Assert.Empty(await host.PersonsAsync(mari.Issuer, mari.ObjectId.ToString("D")));
    }

    [Fact]
    public async Task I40_an_expired_invitation_is_refused_with_its_own_reason()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], expiresOn: EntraHost.Today.AddDays(-1)));
        var mari = new EntraUser(Mari);

        var walk = await EntraFlow.WalkAsync(new TestBrowser(host.Client), fake.Entra, IdentityTestHost.WebRequest(WebScopes).Url(), mari);

        Assert.True(walk.Status == HttpStatusCode.Forbidden, $"An expired invitation must not let anyone in; got {walk}");
        Assert.Contains(IdentityErrors.InvitationExpired, walk.Body, StringComparison.Ordinal);
        Assert.Empty(await host.PersonsAsync(mari.Issuer, mari.ObjectId.ToString("D")));
    }

    // ---- I41: the invite link -------------------------------------------------------------------------

    private static string LinkOf(Guid invitation, string key) =>
        $"{IdentityPaths.Invitation}?tenant={DevTenant.Slug}&id={invitation:D}&key={Uri.EscapeDataString(key)}";

    [Fact]
    public async Task I41_the_invite_link_lets_a_person_in_with_another_email_once()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        var invitation = Guid.NewGuid();
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation, linkKeyHash: IdentityGivens.LinkKeyHash(key)));
        var work = new EntraUser("m.maasikas@fabrikam.test") { TenantId = FakeEntra.FabrikamTenant };
        var browser = new TestBrowser(host.Client);

        var joined = await EntraFlow.WalkAsync(browser, fake.Entra, LinkOf(invitation, key), work);

        Assert.True(joined.Status == HttpStatusCode.OK && joined.Location is null, $"The invite link must end on a page saying the person joined; got {joined}");
        Assert.Contains("Dev tenant", joined.Body, StringComparison.Ordinal);
        var person = Assert.Single(await host.PersonsAsync(work.Issuer, work.ObjectId.ToString("D")));
        Assert.Equal(MemberStatus.Active, (await host.StateAsync<MembershipState>(IdentityStreams.Membership(person.Id)))?.Status);

        // Signed in once: the web app gets a code without another sign-in.
        var request = IdentityTestHost.WebRequest(WebScopes);
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, signInAs: null);
        var code = outcome.Code ?? throw new InvalidOperationException($"The session must carry over to the web app; got {outcome}");
        var me = await host.MeAsync((await OAuthFlow.RedeemCodeAsync(host.Client, request, code)).RequireAccessToken());
        Assert.Equal(person.Id.ToString("D"), me.Subject);

        // The link is single-use: another Entra user gets a refusal page and nothing else.
        var other = new EntraUser("intruder@fabrikam.test", "In Truder") { TenantId = FakeEntra.FabrikamTenant };
        var reused = await EntraFlow.WalkAsync(new TestBrowser(host.Client), fake.Entra, LinkOf(invitation, key), other);
        Assert.True(reused.Status == HttpStatusCode.Forbidden, $"A used link must be refused; got {reused}");
        Assert.Contains(IdentityErrors.InvitationNotPending, reused.Body, StringComparison.Ordinal);
        Assert.Empty(await host.PersonsAsync(other.Issuer, other.ObjectId.ToString("D")));
    }

    [Fact]
    public async Task I41_a_wrong_link_key_is_refused()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation, linkKeyHash: IdentityGivens.LinkKeyHash("the-right-key")));
        var guesser = new EntraUser("guesser@fabrikam.test", "Guess Er") { TenantId = FakeEntra.FabrikamTenant };

        var walk = await EntraFlow.WalkAsync(new TestBrowser(host.Client), fake.Entra, LinkOf(invitation, "a-wrong-key"), guesser);

        Assert.True(walk.Status == HttpStatusCode.Forbidden, $"A wrong key must be refused; got {walk}");
        Assert.Contains(IdentityErrors.InvitationMismatch, walk.Body, StringComparison.Ordinal);
        Assert.Equal(InvitationStatus.Pending, (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.Status);
        Assert.Empty(await host.PersonsAsync(guesser.Issuer, guesser.ObjectId.ToString("D")));
    }

    // ---- I42, I43: issuer and client authentication ---------------------------------------------------

    [Fact]
    public async Task I42_an_ID_token_whose_issuer_names_another_Entra_tenant_than_its_tid_is_refused()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        var forged = new EntraUser(Mari) { TenantId = FakeEntra.ContosoTenant, IssuerOverride = FakeEntra.IssuerOf(FakeEntra.FabrikamTenant) };
        var browser = new TestBrowser(host.Client);

        var outcome = await EntraFlow.AuthorizeAsync(browser, fake.Entra, IdentityTestHost.WebRequest(WebScopes), forged);

        Assert.True(outcome.Code is null, $"A token with a mismatched issuer must not sign anyone in; got {outcome}");
        Assert.Equal(1, fake.Entra.AuthorizeCount);
        Assert.Empty(await host.PersonsAsync(forged.Issuer, forged.ObjectId.ToString("D")));
        Assert.Empty(await host.PersonsAsync(FakeEntra.IssuerOf(FakeEntra.ContosoTenant), forged.ObjectId.ToString("D")));
        Assert.Equal(InvitationStatus.Pending, (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.Status);
        await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(WebScopes));
    }

    [Fact]
    public async Task I43_with_a_client_secret_the_token_request_authenticates_with_the_secret()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo]));

        await host.SignInWebWithEntraAsync(fake.Entra, new EntraUser(Mari), WebScopes);

        var request = Assert.Single(fake.Entra.TokenRequests);
        Assert.False(request.Form.ContainsKey("client_assertion"), "A secret-configured app sends no client assertion");
        Assert.True(
            request.Form.GetValueOrDefault("client_secret") == FakeEntra.ClientSecret || request.Authorization?.Scheme == "Basic",
            "The token request must carry the client secret from the secret store");
    }

    [Fact]
    public async Task I43_with_a_certificate_the_token_request_authenticates_with_a_private_key_jwt()
    {
        using var certificate = SelfSignedCertificate("CN=New Day test-only Entra client");
        using var fake = new FakeEntraScope(certificate);
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo]));

        var token = await host.SignInWebWithEntraAsync(fake.Entra, new EntraUser(Mari), WebScopes);

        Assert.Equal(DevTenant.TenantId, (await host.MeAsync(token.RequireAccessToken())).Tenant);
        var request = Assert.Single(fake.Entra.TokenRequests);
        Assert.Equal("urn:ietf:params:oauth:client-assertion-type:jwt-bearer", request.Form.GetValueOrDefault("client_assertion_type"));
        Assert.False(request.Form.ContainsKey("client_secret"), "A certificate-configured app sends no secret");
    }

    // ---- I44: startup guards --------------------------------------------------------------------------

    [Fact]
    public async Task I44_Entra_without_a_client_secret_or_certificate_refuses_to_start()
    {
        using var fake = new FakeEntraScope();
        var database = await postgres.CreateDatabaseAsync();
        string[] args = ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", .. EntraHost.EntraArgs(fake.Entra, withSecret: false)];

        var error = await StartupErrorAsync(args);

        Assert.Contains(NewDayIdentity.EntraClientSecretName, error.Message, StringComparison.Ordinal);
        Assert.Contains(NewDayIdentity.EntraClientCertificateSecretName, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task I44_Production_without_Entra_refuses_to_start_because_nobody_could_sign_in()
    {
        var database = await postgres.CreateDatabaseAsync();
        string[] args = ["--environment=Production", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", .. TestKeys.A.ToArgs()];

        var error = await StartupErrorAsync(args);

        Assert.Contains("Identity:Entra", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task I44_Production_with_Entra_starts_and_offers_only_Microsoft()
    {
        // Production registers only configured redirect URIs, and those must be https (#194 item 51; M1 in
        // IdentityReviewTests proves no localhost URI is registered), so the web app signs in through one.
        var redirectUri = new Uri("https://app.example.test/signin-callback");
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(
            postgres, fake.Entra, extraArgs: [.. TestKeys.A.ToArgs(), $"--Identity:WebRedirectUris:0={redirectUri}"], environment: "Production");

        var html = await SignInPageAsync(host.Client, IdentityTestHost.WebRequest(WebScopes) with { RedirectUri = redirectUri });
        Assert.True(EntraFlow.OffersMicrosoft(html), "Production signs in with Microsoft");
        Assert.DoesNotContain(PasswordFlow.Inputs(html), i => i.Type == "password");
        Assert.DoesNotContain(DevTenant.Admin, html, StringComparison.Ordinal);
    }

    // ---- I45, I46: MFA proof ----------------------------------------------------------------------------

    [Fact]
    public async Task I45_the_providers_amr_reaches_our_token_and_the_audit_of_the_acceptance_and_of_every_command()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        await host.GivenAsync(EntraHost.Invite(Mari, [new RoleGrant("Admin")]));
        var mari = new EntraUser(Mari) { Amr = ["pwd", "mfa"] };

        var token = (await host.SignInWebWithEntraAsync(fake.Entra, mari, "openid identity.admin")).RequireAccessToken();

        var me = await host.MeAsync(token);
        Assert.Equal(["pwd", "mfa"], me.AuthenticationMethods ?? []);
        var person = Guid.Parse(me.Subject);

        // The acceptance was issued for her, with her proof.
        var acceptance = (await host.VersionsAsync(IdentityStreams.Membership(person)))[0];
        var acceptanceAudit = Assert.Single(await host.AuditAsync(acceptance.CommandId));
        Assert.Equal("identity.accept-invitation", acceptanceAudit.CommandName);
        Assert.Equal(new Actor(person.ToString("D"), ActorKind.Person), acceptanceAudit.Actor);
        Assert.Equal(["pwd", "mfa"], acceptanceAudit.AuthenticationMethods ?? []);

        // A command she runs carries it too.
        var commandId = Guid.NewGuid();
        await host.ExecuteOverRestAsync(token, "identity.invite-person", new JsonObject
        {
            ["commandId"] = commandId,
            ["invitationId"] = Guid.NewGuid(),
            ["email"] = "colleague@contoso.test",
            ["expiresOn"] = EntraHost.Today.AddDays(7).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["roles"] = new JsonArray(),
        });
        var audit = Assert.Single(await host.AuditAsync(commandId));
        Assert.Equal(new Actor(person.ToString("D"), ActorKind.Person), audit.Actor);
        Assert.Equal(["pwd", "mfa"], audit.AuthenticationMethods ?? []);
    }

    [Fact]
    public async Task I46_without_amr_from_Entra_nothing_is_claimed()
    {
        using var fake = new FakeEntraScope();
        await using var host = await EntraHost.StartAsync(postgres, fake.Entra);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo]));

        var token = await host.SignInWebWithEntraAsync(fake.Entra, new EntraUser(Mari), WebScopes);

        Assert.Empty((await host.MeAsync(token.RequireAccessToken())).AuthenticationMethods ?? []);
    }

    [Fact]
    public async Task I46_the_password_less_dev_sign_in_claims_nothing()
    {
        await using var host = await EntraHost.StartAsync(postgres, fake: null);
        var request = IdentityTestHost.WebRequest(WebScopes);
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, DevTenant.Accountant);
        var token = await OAuthFlow.RedeemCodeAsync(host.Client, request, outcome.Code ?? throw new InvalidOperationException($"Dev sign-in must give a code; got {outcome}"));

        Assert.Empty((await host.MeAsync(token.RequireAccessToken())).AuthenticationMethods ?? []);
    }

    [Fact]
    public async Task I46_the_dev_password_sign_in_records_pwd()
    {
        const string password = "Test-Only-Admin-Pw-91c0";
        string[] args =
        [
            "--environment=Staging",
            $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}",
            .. TestKeys.A.ToArgs(),
            "--Identity:DevPasswordSignIn=true",
            $"--Secrets:{DevTenant.PasswordSecretName(DevTenant.Admin)}={password}",
        ];
        await using var host = await ConfiguredHost.StartAsync(args, ConfiguredHost.Https);

        var token = await PasswordFlow.SignInWebAsync(host, DevTenant.Admin, password, WebScopes);

        Assert.Equal(["pwd"], (await host.MeAsync(token.RequireAccessToken())).AuthenticationMethods ?? []);
    }

    // ---- helpers ------------------------------------------------------------------------------------------

    /// <summary>Builds and starts a host with <paramref name="args"/>; returns the <see cref="InvalidOperationException"/> it refused with.</summary>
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

    private static X509Certificate2 SelfSignedCertificate(string subject)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        // Round-trip through PKCS#12 so the private key is exportable, as a Key Vault certificate is.
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    /// <summary>A fake Entra for one test (it holds an RSA key).</summary>
    private sealed class FakeEntraScope(X509Certificate2? certificate = null) : IDisposable
    {
        public FakeEntra Entra { get; } = new() { ClientCertificate = certificate };

        public void Dispose() => Entra.Dispose();
    }
}
