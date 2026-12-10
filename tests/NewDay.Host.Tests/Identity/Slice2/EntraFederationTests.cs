using System.Net;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// #46, spec section 7 (10 Nov revision): the security edges of signing in through Entra. Unknown directories
/// (I50), accounts Entra refuses (I51), revoked members (I52), ID tokens that must not be trusted (I53), state,
/// correlation and replay (I54), identity and tenant isolation (I55), and what is left after the session ends
/// (I47). Every negative test also proves the browser really reached Entra, so it cannot pass just because
/// Entra sign-in is missing. Against the in-process <see cref="FakeEntra"/>; never real Entra. Needs Docker.
/// </summary>
public sealed class EntraFederationTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string WebScopes = "openid customer.write sales.post";
    private const string Mari = "mari@contoso.test";

    private static readonly RoleGrant AccountantOfDemo = new("Accountant", [DevTenant.DemoCompanyId]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string WebAuthorizeUrl(string? tenant = null) => (IdentityTestHost.WebRequest(WebScopes) with { Tenant = tenant }).Url();

    /// <summary>A refusal page: 403 HTML naming <paramref name="code"/>, no redirect, no code.</summary>
    private static void AssertRefusalPage(EntraWalk walk, string code)
    {
        Assert.True(walk.Status == HttpStatusCode.Forbidden && walk.Location is null, $"Expected a 403 page naming {code}; got {walk}");
        Assert.Contains(code, walk.Body, StringComparison.Ordinal);
        Assert.Contains("<html", walk.Body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>No sign-in session in the browser, no person for the identity, and the invitation (if any) still pending.</summary>
    private static async Task AssertNothingGrantedAsync(EntraHost host, TestBrowser browser, EntraUser user, Guid? invitation = null)
    {
        Assert.Empty(await host.PersonsAsync(user.Issuer, user.ObjectId.ToString("D")));
        if (invitation is { } id)
        {
            Assert.Equal(InvitationStatus.Pending, (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(id)))?.Status);
        }

        await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(WebScopes));
    }

    // ---- I50: a directory that is not allowed ----------------------------------------------------------

    [Fact]
    public async Task I50_a_user_from_a_directory_outside_AllowedTenants_is_refused_even_with_an_invitation()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite("ann@northwind.test", [AccountantOfDemo], invitation));
        var ann = new EntraUser("ann@northwind.test", "Ann") { TenantId = FakeEntra.NorthwindTenant };
        var browser = new TestBrowser(host.Client);

        var walk = await EntraFlow.WalkAsync(browser, fake, WebAuthorizeUrl(), ann);

        Assert.Equal(1, fake.AuthorizeCount);
        AssertRefusalPage(walk, IdentityErrors.UnknownTenant);
        Assert.DoesNotContain(IdentityErrors.NotInvited, walk.Body, StringComparison.Ordinal);
        await AssertNothingGrantedAsync(host, browser, ann, invitation);
    }

    [Fact]
    public async Task I50_the_page_for_an_unknown_directory_does_not_reveal_whether_the_email_is_invited()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        await host.GivenAsync(EntraHost.Invite("ann@northwind.test", [AccountantOfDemo]));
        var invited = new EntraUser("ann@northwind.test", "Ann") { TenantId = FakeEntra.NorthwindTenant };
        var stranger = new EntraUser("bob@northwind.test", "Bob") { TenantId = FakeEntra.NorthwindTenant };

        var first = await EntraFlow.WalkAsync(new TestBrowser(host.Client), fake, WebAuthorizeUrl(), invited);
        var second = await EntraFlow.WalkAsync(new TestBrowser(host.Client), fake, WebAuthorizeUrl(), stranger);

        Assert.Equal(2, fake.AuthorizeCount);
        AssertRefusalPage(first, IdentityErrors.UnknownTenant);
        AssertRefusalPage(second, IdentityErrors.UnknownTenant);
        Assert.DoesNotContain(IdentityErrors.NotInvited, second.Body, StringComparison.Ordinal);
    }

    // ---- I51: Entra refuses the account ----------------------------------------------------------------

    [Fact]
    public async Task I51_an_account_Entra_reports_disabled_gets_a_refusal_page_and_no_code_is_redeemed()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        var disabled = new EntraUser(Mari) { Disabled = true };
        var browser = new TestBrowser(host.Client);

        var walk = await EntraFlow.WalkAsync(browser, fake, WebAuthorizeUrl(), disabled);

        Assert.Equal(1, fake.AuthorizeCount);
        AssertRefusalPage(walk, IdentityErrors.ProviderRefused);
        Assert.Empty(fake.TokenRequests);
        await AssertNothingGrantedAsync(host, browser, disabled, invitation);
    }

    // ---- I52: a revoked member ----------------------------------------------------------------------------

    [Fact]
    public async Task I52_a_revoked_member_who_signs_in_with_Entra_again_is_refused_and_not_re_accepted()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo]));
        var mari = new EntraUser(Mari);
        var person = Guid.Parse((await host.MeAsync((await host.SignInWebWithEntraAsync(fake, mari, WebScopes)).RequireAccessToken())).Subject);
        await host.GivenAsync(new RevokeMembership(Guid.NewGuid(), person));
        var versions = (await host.VersionsAsync(IdentityStreams.Membership(person))).Count;
        var browser = new TestBrowser(host.Client);

        var walk = await EntraFlow.WalkAsync(browser, fake, WebAuthorizeUrl(), mari);

        Assert.Equal(2, fake.AuthorizeCount);
        Assert.Null(EntraFlow.CodeOf(walk));
        AssertRefusalPage(walk, AccessErrorCodes.NoMembership);
        Assert.Equal(versions, (await host.VersionsAsync(IdentityStreams.Membership(person))).Count);
        Assert.Equal(MemberStatus.Revoked, (await host.StateAsync<MembershipState>(IdentityStreams.Membership(person)))?.Status);
        await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(WebScopes));
    }

    // ---- I53: ID tokens that must not be trusted ------------------------------------------------------------

    [Theory]
    [InlineData("expired")]
    [InlineData("not-yet-valid")]
    [InlineData("other-audience")]
    [InlineData("unknown-signing-key")]
    [InlineData("no-nonce")]
    [InlineData("other-nonce")]
    [InlineData("tid-of-another-directory")]
    [InlineData("tid-not-a-directory-id")]
    public async Task I53_an_ID_token_that_fails_validation_signs_nobody_in(string defect)
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        var mari = new EntraUser(Mari);
        var bad = defect switch
        {
            // The handler allows 5 minutes of clock skew; these are well beyond it.
            "expired" => mari with { TimeShift = TimeSpan.FromHours(-2) },
            "not-yet-valid" => mari with { TimeShift = TimeSpan.FromHours(1) },
            "other-audience" => mari with { AudienceOverride = "00000000-0000-4000-8000-00000000beef" },
            "unknown-signing-key" => mari with { SignedByUnknownKey = true },
            "no-nonce" => mari with { NonceOverride = "" },
            "other-nonce" => mari with { NonceOverride = "nonce-of-another-sign-in" },
            "tid-of-another-directory" => mari with { TenantClaimOverride = FakeEntra.FabrikamTenant.ToString("D") },
            "tid-not-a-directory-id" => mari with { TenantClaimOverride = "organizations" },
            _ => throw new ArgumentOutOfRangeException(nameof(defect)),
        };
        var browser = new TestBrowser(host.Client);

        var walk = await EntraFlow.WalkAsync(browser, fake, WebAuthorizeUrl(), bad);

        Assert.Equal(1, fake.AuthorizeCount);
        Assert.Single(fake.TokenRequests); // the code was redeemed: the refusal is about the token itself
        Assert.Null(EntraFlow.CodeOf(walk));
        AssertRefusalPage(walk, IdentityErrors.SignInFailed);
        await AssertNothingGrantedAsync(host, browser, mari, invitation);
    }

    // ---- I54: state, correlation and replay -------------------------------------------------------------------

    [Fact]
    public async Task I54_a_callback_in_a_browser_that_did_not_start_the_sign_in_is_refused_and_redeems_no_code()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        var mari = new EntraUser(Mari);
        var victim = new TestBrowser(host.Client);
        var attacker = new TestBrowser(host.Client);
        var callback = fake.Authorize(await EntraFlow.ReachEntraAsync(attacker, WebAuthorizeUrl()), mari);

        // Login CSRF: the attacker's callback is planted in the victim's browser.
        var planted = await EntraFlow.DeliverAsync(victim, callback);

        AssertRefusalPage(planted, IdentityErrors.SignInFailed);
        Assert.Empty(fake.TokenRequests);
        await AssertNothingGrantedAsync(host, victim, mari, invitation);

        // The browser that started the sign-in can still finish it with the same callback.
        var own = await EntraFlow.DeliverAsync(attacker, callback);
        Assert.True(EntraFlow.CodeOf(own) is not null, $"The browser that started the sign-in must still get a code; got {own}");
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("missing")]
    public async Task I54_a_callback_with_a_changed_or_missing_state_is_refused_and_redeems_no_code(string state)
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        var mari = new EntraUser(Mari);
        var browser = new TestBrowser(host.Client);
        var callback = fake.Authorize(await EntraFlow.ReachEntraAsync(browser, WebAuthorizeUrl()), mari);
        Assert.Contains(callback.Fields, f => f.Key == "state");
        var fields = state == "changed"
            ? callback.Fields.Select(f => f.Key == "state" ? KeyValuePair.Create("state", f.Value + "x") : f).ToList()
            : callback.Fields.Where(f => f.Key != "state").ToList();

        var walk = await EntraFlow.DeliverAsync(browser, callback with { Fields = fields });

        AssertRefusalPage(walk, IdentityErrors.SignInFailed);
        Assert.Empty(fake.TokenRequests);
        await AssertNothingGrantedAsync(host, browser, mari, invitation);
    }

    [Fact]
    public async Task I54_a_callback_sent_a_second_time_is_refused_and_redeems_nothing_again()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo]));
        var mari = new EntraUser(Mari);
        var browser = new TestBrowser(host.Client);
        var callback = fake.Authorize(await EntraFlow.ReachEntraAsync(browser, WebAuthorizeUrl()), mari);
        var first = await EntraFlow.DeliverAsync(browser, callback);
        Assert.True(EntraFlow.CodeOf(first) is not null, $"The first delivery must sign Mari in; got {first}");

        var replayedHere = await EntraFlow.DeliverAsync(browser, callback);
        var replayedElsewhere = await EntraFlow.DeliverAsync(new TestBrowser(host.Client), callback);

        AssertRefusalPage(replayedHere, IdentityErrors.SignInFailed);
        AssertRefusalPage(replayedElsewhere, IdentityErrors.SignInFailed);
        Assert.Single(fake.TokenRequests);
        Assert.Single(await host.PersonsAsync(mari.Issuer, mari.ObjectId.ToString("D")));
    }

    [Fact]
    public async Task I54_an_ID_token_replayed_from_an_earlier_sign_in_is_refused_by_its_nonce()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo]));
        var mari = new EntraUser(Mari);
        await host.SignInWebWithEntraAsync(fake, mari, WebScopes);
        Assert.True(fake.IssuedIdTokens.TryPeek(out var earlier), "The first sign-in must have received an ID token");
        fake.ReplayIdToken = earlier; // still signed, unexpired, for our audience: only its nonce is stale
        var browser = new TestBrowser(host.Client);

        var walk = await EntraFlow.WalkAsync(browser, fake, WebAuthorizeUrl(), mari);

        Assert.Equal(2, fake.AuthorizeCount);
        Assert.Null(EntraFlow.CodeOf(walk));
        AssertRefusalPage(walk, IdentityErrors.SignInFailed);
        await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(WebScopes));
    }

    // ---- I55: identity and tenant isolation ----------------------------------------------------------------------

    [Fact]
    public async Task I55_the_same_oid_and_email_from_another_directory_is_another_identity()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo]));
        var mari = new EntraUser(Mari);
        var person = (await host.MeAsync((await host.SignInWebWithEntraAsync(fake, mari, WebScopes)).RequireAccessToken())).Subject;
        var lookalike = new EntraUser(Mari, "Mari Maasikas") { TenantId = FakeEntra.FabrikamTenant, ObjectId = mari.ObjectId };
        var browser = new TestBrowser(host.Client);

        var walk = await EntraFlow.WalkAsync(browser, fake, WebAuthorizeUrl(), lookalike);

        Assert.Equal(2, fake.AuthorizeCount);
        AssertRefusalPage(walk, IdentityErrors.NotInvited);
        Assert.Empty(await host.PersonsAsync(lookalike.Issuer, lookalike.ObjectId.ToString("D")));
        Assert.Equal(person, Assert.Single(await host.PersonsAsync(mari.Issuer, mari.ObjectId.ToString("D"))).Id.ToString("D"));
        await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(WebScopes));
    }

    [Fact]
    public async Task I55_a_federated_member_of_dev_gets_nothing_in_a_tenant_where_she_has_no_membership()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo]));
        var mari = new EntraUser(Mari);
        var browser = new TestBrowser(host.Client);
        var request = IdentityTestHost.WebRequest(WebScopes + " setup.admin identity.admin");
        var dev = await EntraFlow.AuthorizeAsync(browser, fake, request, mari);
        var devToken = await OAuthFlow.RedeemCodeAsync(host.Client, request, dev.Code ?? throw new InvalidOperationException($"Mari must sign in to dev; got {dev}"));
        var person = Guid.Parse((await host.MeAsync(devToken.RequireAccessToken())).Subject);
        await SeedOtherTenantWithAdminRoleAsync(host, person);

        var other = await OAuthFlow.AuthorizeAsync(browser, IdentityTestHost.WebRequest(WebScopes) with { Tenant = OtherSlug }, signInAs: null);

        Assert.Null(other.Code);
        Assert.Equal("access_denied", other.Error);
        var again = await host.SignInWebWithEntraAsync(fake, mari, WebScopes + " setup.admin identity.admin");
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, again.Scopes);
        Assert.DoesNotContain(NewDayScopes.IdentityAdmin, again.Scopes);
    }

    [Fact]
    public async Task I55_a_sign_in_for_another_tenant_does_not_accept_an_invitation_of_dev()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite("ann@contoso.test", [AccountantOfDemo], invitation));
        await SeedOtherTenantWithAdminRoleAsync(host, Guid.NewGuid());
        var ann = new EntraUser("ann@contoso.test", "Ann");
        var browser = new TestBrowser(host.Client);

        var walk = await EntraFlow.WalkAsync(browser, fake, WebAuthorizeUrl(OtherSlug), ann);

        Assert.Equal(1, fake.AuthorizeCount);
        Assert.Null(EntraFlow.CodeOf(walk));
        Assert.Equal(InvitationStatus.Pending, (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.Status);
    }

    // ---- I47: what is left once the session ends ------------------------------------------------------------------

    [Fact]
    public async Task I47_after_the_callback_only_the_token_services_own_session_cookies_remain_and_ending_them_ends_the_sign_in()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo]));
        var mari = new EntraUser(Mari);

        // The cookies a dev sign-in leaves: the token service's own session (and antiforgery).
        var devBrowser = new TestBrowser(host.Client);
        Assert.NotNull((await OAuthFlow.AuthorizeAsync(devBrowser, IdentityTestHost.WebRequest(WebScopes), DevTenant.Accountant)).Code);
        var sessionCookies = devBrowser.CookieNames;

        var browser = new TestBrowser(host.Client);
        var signedIn = await EntraFlow.AuthorizeAsync(browser, fake, IdentityTestHost.WebRequest(WebScopes), mari);
        Assert.True(signedIn.Code is not null, $"Mari must sign in; got {signedIn}");
        var firstNonce = fake.LastAuthorizeQuery.GetValueOrDefault("nonce");
        var firstState = fake.LastAuthorizeQuery.GetValueOrDefault("state");

        // No external-login, correlation or nonce cookie survives the callback.
        Assert.All(browser.CookieNames, name => Assert.Contains(name, sessionCookies));

        // The session ends (as #235's end-session endpoint does): nothing else signs her back in.
        foreach (var name in browser.CookieNames)
        {
            browser.Forget(name);
        }

        await OAuthFlow.ChallengeAsync(browser, IdentityTestHost.WebRequest(WebScopes));

        // Signing in again goes to Entra again, with a new state and nonce, PKCE and an account picker.
        var again = await EntraFlow.AuthorizeAsync(browser, fake, IdentityTestHost.WebRequest(WebScopes), mari);
        Assert.NotNull(again.Code);
        Assert.Equal(2, fake.AuthorizeCount);
        var query = fake.LastAuthorizeQuery;
        Assert.False(string.IsNullOrEmpty(query.GetValueOrDefault("nonce")), "Every upstream sign-in must send a nonce");
        Assert.NotEqual(firstNonce, query.GetValueOrDefault("nonce"));
        Assert.NotEqual(firstState, query.GetValueOrDefault("state"));
        Assert.Equal("S256", query.GetValueOrDefault("code_challenge_method"));
        Assert.Equal("select_account", query.GetValueOrDefault("prompt"));
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    private const string OtherSlug = "other";

    /// <summary>A second tenant "other" where <paramref name="person"/> holds the Admin role but no membership (test setup).</summary>
    private static Task<int> SeedOtherTenantWithAdminRoleAsync(EntraHost host, Guid person) =>
        host.ReadStoreAsync(async db =>
        {
            var tenant = Guid.NewGuid();
            db.Tenants.Add(new TenantRecord { Id = tenant, Slug = OtherSlug, Name = "Other tenant" });
            db.PermissionSets.Add(new PermissionSetRecord { Id = Guid.NewGuid(), TenantId = tenant, Name = "Everything", Commands = ["*"] });
            db.Roles.Add(new RoleRecord { Id = Guid.NewGuid(), TenantId = tenant, Name = "Admin", PermissionSets = ["Everything"] });
            db.RoleAssignments.Add(new RoleAssignmentRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenant,
                PrincipalId = person,
                Role = "Admin",
                Companies = null,
                ValidFrom = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1),
                ValidTo = null,
            });
            return await db.SaveChangesAsync(Ct);
        });
}
