using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NewDay.Host.Tests.Identity.InviteLinks;

/// <summary>
/// docs/specs/platform-hooks-invites.md Q23–Q25 (#284): only a person's token issued to the web app
/// (<see cref="DevTenant.WebClientId"/>) may fetch an invite link. A person's token from the MCP client or any other
/// person client is refused <c>identity.link-needs-web-app</c> before a key exists, whichever provider the person
/// signed in with (dev sign-in, fake Entra). Q32 (#285): every declared endpoint contract is a mapped route.
/// Needs Docker (PostgreSQL and the token service, with the fake Entra ID).
/// </summary>
public sealed class InvitationLinkClientTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminScopes = "openid identity.admin";
    private const string Mari = "mari@contoso.test";
    private const string Eva = "eva@contoso.test";

    /// <summary>A second client whose tokens are a person's (<see cref="ClientKind.Web"/>) but which is not the web app.</summary>
    private const string OtherPersonClient = "newday-test-desktop";

    private static readonly RoleGrant AccountantOfDemo = new("Accountant", [DevTenant.DemoCompanyId]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string LinkPath(Guid invitation) =>
        IdentityPaths.InvitationLink.Replace("{invitationId}", invitation.ToString("D"), StringComparison.Ordinal);

    private static async Task<HttpResponseMessage> RequestLinkAsync(HttpClient client, string token, Guid invitation, Guid commandId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, LinkPath(invitation))
        {
            Content = new StringContent(new JsonObject { ["commandId"] = commandId }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, Ct);
    }

    /// <summary>Registers a public code + PKCE client in OpenIddict and in New Day as a person client (not the web app).</summary>
    private static async Task<Uri> RegisterOtherPersonClientAsync(IServiceProvider services)
    {
        var redirect = new Uri("http://127.0.0.1:47123/callback");
        await using var scope = services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = OtherPersonClient,
            ClientType = ClientTypes.Public,
            ApplicationType = ApplicationTypes.Native,
            ConsentType = ConsentTypes.Implicit,
            DisplayName = "Test desktop app",
            Requirements = { Requirements.Features.ProofKeyForCodeExchange },
        };
        descriptor.RedirectUris.Add(redirect);
        descriptor.Permissions.UnionWith(
        [
            Permissions.Endpoints.Authorization,
            Permissions.Endpoints.Token,
            Permissions.GrantTypes.AuthorizationCode,
            Permissions.GrantTypes.RefreshToken,
            Permissions.ResponseTypes.Code,
            Permissions.Prefixes.Scope + NewDayScopes.IdentityAdmin,
        ]);
        await applications.CreateAsync(descriptor, Ct);

        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        db.Clients.Add(new ClientRecord { ClientId = OtherPersonClient, Kind = ClientKind.Web, DisplayName = "Test desktop app" });
        await db.SaveChangesAsync(Ct);
        return redirect;
    }

    private static AuthorizeRequest OtherClientRequest(Uri redirect) => new(OtherPersonClient, redirect, AdminScopes);

    /// <summary>Signs in with the dev sign-in page through <paramref name="request"/>'s client (no consent page) and redeems the code.</summary>
    private static async Task<string> DevSignInAsync(HttpClient client, AuthorizeRequest request, string user)
    {
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(client), request, user, consent: null);
        var code = outcome.Code ?? throw new InvalidOperationException($"Precondition: {request.ClientId} must get a code for {user}; got {outcome}");
        var token = await OAuthFlow.RedeemCodeAsync(client, request, code);
        Assert.True(token.Scopes.Contains(NewDayScopes.IdentityAdmin), $"Precondition: the token of {request.ClientId} must carry identity.admin; got '{token.Scope}'");
        return token.RequireAccessToken();
    }

    /// <summary>Signs in with the dev sign-in page through <paramref name="request"/>'s client and returns the whole token answer.</summary>
    private static async Task<TokenResult> DevSignInWithRefreshAsync(HttpClient client, AuthorizeRequest request, string user)
    {
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(client), request, user, consent: null);
        var code = outcome.Code ?? throw new InvalidOperationException($"Precondition: {request.ClientId} must get a code for {user}; got {outcome}");
        var token = await OAuthFlow.RedeemCodeAsync(client, request, code);
        Assert.False(string.IsNullOrEmpty(token.RefreshToken), $"Precondition: {request.ClientId} must get a refresh token; got {token.Status}: {token.Body}");
        return token;
    }

    /// <summary>Signs in with the fake Entra through <paramref name="request"/>'s client and redeems the code.</summary>
    private static async Task<string> EntraSignInAsync(HttpClient client, FakeEntra fake, AuthorizeRequest request, EntraUser user)
    {
        var outcome = await EntraFlow.AuthorizeAsync(new TestBrowser(client), fake, request, user);
        var code = outcome.Code ?? throw new InvalidOperationException($"Precondition: {request.ClientId} must get a code after Entra sign-in; got {outcome}");
        var token = await OAuthFlow.RedeemCodeAsync(client, request, code);
        Assert.True(token.Scopes.Contains(NewDayScopes.IdentityAdmin), $"Precondition: the token of {request.ClientId} must carry identity.admin; got '{token.Scope}'");
        return token.RequireAccessToken();
    }

    /// <summary>The refusal of Q23–Q25: 403 link-needs-web-app with its rule and no link, and nothing saved or audited.</summary>
    private static async Task AssertRefusedAsWrongClientAsync(EntraHost host, HttpResponseMessage response, Guid invitation, Guid commandId, int versionsBefore, string? hashBefore)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.False(body.Contains("\"link\"", StringComparison.Ordinal), "A refusal must carry no link: " + body);
        var error = await EntraHost.ErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal((IdentityErrors.LinkNeedsWebApp, (string?)null, "link-needs-web-app"), (error.Code, error.Field, error.Rule));

        Assert.Equal(versionsBefore, (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count);
        Assert.Equal(hashBefore, (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.LinkKeyHash);
        Assert.Empty(await host.AuditAsync(commandId));
    }

    // ---- Q23: another person client, dev sign-in ---------------------------------------------------------------------

    [Fact]
    public async Task Q23_a_person_token_of_another_person_client_cannot_fetch_a_link_but_the_web_app_token_can()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var redirect = await RegisterOtherPersonClientAsync(host.App.Services);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        var versions = (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count;

        var otherToken = await DevSignInAsync(host.Client, OtherClientRequest(redirect), DevTenant.Admin);
        var me = await host.MeAsync(otherToken);
        Assert.Equal((ActorKind.Person, OtherPersonClient), (me.Kind, me.ClientId));

        var commandId = Guid.NewGuid();
        using (var refused = await RequestLinkAsync(host.Client, otherToken, invitation, commandId))
        {
            await AssertRefusedAsWrongClientAsync(host, refused, invitation, commandId, versions, hashBefore: null);
        }

        // The same person through the web app gets the link: the refusal is about the client, not the person.
        var webToken = await DevSignInAsync(host.Client, IdentityTestHost.WebRequest(AdminScopes), DevTenant.Admin);
        Assert.Equal(DevTenant.WebClientId, (await host.MeAsync(webToken)).ClientId);
        using var granted = await RequestLinkAsync(host.Client, webToken, invitation, Guid.NewGuid());
        var text = await granted.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(granted.StatusCode, HttpStatusCode.OK, $"The web app's token must get the link; got {granted.StatusCode}: {text}");
        var link = JsonSerializer.Deserialize<InvitationLink>(text, IdentityTestHost.Json)!;
        var key = QueryHelpers.ParseQuery(new Uri(link.Link).Query)["key"].ToString();
        Assert.Equal(IdentityGivens.LinkKeyHash(key), (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.LinkKeyHash);
    }

    // ---- Q24: the MCP client with a person's token ---------------------------------------------------------------------

    [Fact]
    public async Task Q24_the_MCP_client_signed_in_with_a_person_token_cannot_fetch_a_link()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        var versions = (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count;

        // The MCP client registered as a person client: its tokens are the person's, not an agent's.
        await host.ReadStoreAsync(async db =>
        {
            var mcp = await db.Clients.SingleAsync(c => c.ClientId == DevTenant.McpClientId, Ct);
            mcp.Kind = ClientKind.Web;
            return await db.SaveChangesAsync(Ct);
        });

        var mcpToken = await DevSignInAsync(host.Client, IdentityTestHost.McpRequest(AdminScopes), DevTenant.Admin);
        var me = await host.MeAsync(mcpToken);
        Assert.Equal((ActorKind.Person, DevTenant.McpClientId), (me.Kind, me.ClientId));

        var commandId = Guid.NewGuid();
        using var refused = await RequestLinkAsync(host.Client, mcpToken, invitation, commandId);

        await AssertRefusedAsWrongClientAsync(host, refused, invitation, commandId, versions, hashBefore: null);
    }

    // ---- Q25: the same rule for a person who signed in with Entra --------------------------------------------------------

    [Fact]
    public async Task Q25_an_Entra_person_gets_a_link_through_the_web_app_and_is_refused_through_another_client()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var redirect = await RegisterOtherPersonClientAsync(host.App.Services);
        await host.GivenAsync(EntraHost.Invite(Eva, [new RoleGrant("Admin")]));
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        var eva = new EntraUser(Eva, "Eva Admin");

        // Through the web app: the token's client is New Day's web app, whatever Entra's own app id is.
        var webToken = await EntraSignInAsync(host.Client, fake, IdentityTestHost.WebRequest(AdminScopes), eva);
        var me = await host.MeAsync(webToken);
        Assert.Equal((ActorKind.Person, DevTenant.WebClientId), (me.Kind, me.ClientId));
        using (var granted = await RequestLinkAsync(host.Client, webToken, invitation, Guid.NewGuid()))
        {
            var text = await granted.Content.ReadAsStringAsync(Ct);
            IdentityTestHost.ExpectStatus(granted.StatusCode, HttpStatusCode.OK, $"An Entra person on the web app must get the link; got {granted.StatusCode}: {text}");
            var link = JsonSerializer.Deserialize<InvitationLink>(text, IdentityTestHost.Json)!;
            var key = QueryHelpers.ParseQuery(new Uri(link.Link).Query)["key"].ToString();
            Assert.Equal(IdentityGivens.LinkKeyHash(key), (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.LinkKeyHash);
        }

        var versions = (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count;
        var hash = (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.LinkKeyHash;
        Assert.NotNull(hash);

        // Through another person client: refused, and the first link stays the record's.
        var otherToken = await EntraSignInAsync(host.Client, fake, OtherClientRequest(redirect), eva);
        var otherMe = await host.MeAsync(otherToken);
        Assert.Equal((ActorKind.Person, OtherPersonClient, me.Subject), (otherMe.Kind, otherMe.ClientId, otherMe.Subject));
        var commandId = Guid.NewGuid();
        using var refused = await RequestLinkAsync(host.Client, otherToken, invitation, commandId);

        await AssertRefusedAsWrongClientAsync(host, refused, invitation, commandId, versions, hash);
    }

    // ---- Q34: a refreshed token keeps its client ------------------------------------------------------------------------

    [Fact]
    public async Task Q34_a_refreshed_token_keeps_the_client_check()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var redirect = await RegisterOtherPersonClientAsync(host.App.Services);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        const string scopes = AdminScopes + " offline_access";

        var other = await DevSignInWithRefreshAsync(host.Client, OtherClientRequest(redirect) with { Scope = scopes }, DevTenant.Admin);
        var otherRefreshed = await OAuthFlow.RefreshAsync(host.Client, OtherPersonClient, other.RefreshToken!);
        var otherToken = otherRefreshed.RequireAccessToken();
        Assert.NotEqual(other.AccessToken, otherToken);
        Assert.Equal((ActorKind.Person, OtherPersonClient), ((await host.MeAsync(otherToken)).Kind, (await host.MeAsync(otherToken)).ClientId));
        var versions = (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count;
        var commandId = Guid.NewGuid();
        using (var refused = await RequestLinkAsync(host.Client, otherToken, invitation, commandId))
        {
            await AssertRefusedAsWrongClientAsync(host, refused, invitation, commandId, versions, hashBefore: null);
        }

        var web = await DevSignInWithRefreshAsync(host.Client, IdentityTestHost.WebRequest(scopes), DevTenant.Admin);
        var webToken = (await OAuthFlow.RefreshAsync(host.Client, DevTenant.WebClientId, web.RefreshToken!)).RequireAccessToken();
        Assert.NotEqual(web.AccessToken, webToken);
        using var granted = await RequestLinkAsync(host.Client, webToken, invitation, Guid.NewGuid());
        IdentityTestHost.ExpectStatus(granted.StatusCode, HttpStatusCode.OK, $"The web app's refreshed token must get the link; got {granted.StatusCode}: {await granted.Content.ReadAsStringAsync(Ct)}");
    }

    // ---- Q35: the body is the declared record ---------------------------------------------------------------------------

    private static async Task<HttpResponseMessage> PostLinkBodyAsync(HttpClient client, string token, string path, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, Ct);
    }

    /// <summary>A UUID version 8 (RFC 9562 variant): the kernel's derived ids, refused from clients.</summary>
    private static Guid Version8()
    {
        var bytes = Guid.NewGuid().ToByteArray(bigEndian: true);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    [Fact]
    public async Task Q35_the_link_body_is_read_as_the_declared_record_unknown_members_empty_and_reserved_ids_are_refused()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation));
        var versions = (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count;
        var admin = await DevSignInAsync(host.Client, IdentityTestHost.WebRequest(AdminScopes), DevTenant.Admin);

        using (var extra = await PostLinkBodyAsync(host.Client, admin, LinkPath(invitation), new JsonObject { ["commandId"] = Guid.NewGuid(), ["extra"] = 1 }.ToJsonString()))
        {
            var error = await EntraHost.ErrorAsync(extra, HttpStatusCode.BadRequest);
            Assert.Equal((ContractErrorCodes.InvalidPayload, "extra", "schema"), (error.Code, error.Field, error.Rule));
        }

        using (var empty = await PostLinkBodyAsync(host.Client, admin, LinkPath(invitation), new JsonObject { ["commandId"] = Guid.Empty }.ToJsonString()))
        {
            var error = await EntraHost.ErrorAsync(empty, HttpStatusCode.BadRequest);
            Assert.Equal((ContractErrorCodes.InvalidPayload, "commandId", "command-id-required"), (error.Code, error.Field, error.Rule));
        }

        var v8 = Version8();
        Assert.Equal(8, v8.Version);
        using (var reserved = await PostLinkBodyAsync(host.Client, admin, LinkPath(invitation), new JsonObject { ["commandId"] = v8 }.ToJsonString()))
        {
            var error = await EntraHost.ErrorAsync(reserved, HttpStatusCode.BadRequest);
            Assert.Equal((KernelErrorCodes.ReservedId, "commandId"), (error.Code, error.Field));
        }

        Assert.Equal(versions, (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count);
        Assert.Null((await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.LinkKeyHash);
    }

    // ---- Q36: the declared answers are the real ones --------------------------------------------------------------------

    [Fact]
    public async Task Q36_an_anonymous_request_is_a_401_with_a_typed_error_and_a_bearer_challenge()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        using var request = new HttpRequestMessage(HttpMethod.Post, LinkPath(Guid.NewGuid()))
        {
            Content = new StringContent(new JsonObject { ["commandId"] = Guid.NewGuid() }.ToJsonString(), Encoding.UTF8, "application/json"),
        };

        using var response = await host.Client.SendAsync(request, Ct);

        Assert.Contains(response.Headers.WwwAuthenticate, h => string.Equals(h.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase));
        var error = await EntraHost.ErrorAsync(response, HttpStatusCode.Unauthorized);
        Assert.Equal(AccessErrorCodes.Unauthenticated, error.Code);
    }

    [Fact]
    public async Task Q36_an_invitation_id_that_is_not_a_uuid_is_a_typed_400()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var admin = await DevSignInAsync(host.Client, IdentityTestHost.WebRequest(AdminScopes), DevTenant.Admin);
        var path = IdentityPaths.InvitationLink.Replace("{invitationId}", "not-a-uuid", StringComparison.Ordinal);

        using var response = await PostLinkBodyAsync(host.Client, admin, path, new JsonObject { ["commandId"] = Guid.NewGuid() }.ToJsonString());

        var error = await EntraHost.ErrorAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal((ContractErrorCodes.InvalidPayload, "invitationId"), (error.Code, error.Field));
    }

    // ---- Q32: the declared endpoint contracts are the mapped routes -----------------------------------------------------

    [Fact]
    public async Task Q32_every_declared_endpoint_contract_is_a_mapped_route_with_its_method()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var declared = host.App.Services.GetRequiredService<ModuleCatalog>().Endpoints;
        IEndpointRouteBuilder routes = host.App;
        var mapped = routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Select(e => (Template: "/" + (e.RoutePattern.RawText ?? "").TrimStart('/'), Methods: e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? []))
            .ToArray();

        Assert.Contains(declared, d => d.Module == IdentityModule.ModuleName && d.Contract.Path == IdentityPaths.InvitationLink && d.Contract.Method == "POST");
        foreach (var endpoint in declared)
        {
            var contract = endpoint.Contract;
            Assert.True(
                mapped.Any(m => string.Equals(m.Template, contract.Path, StringComparison.OrdinalIgnoreCase)
                    && m.Methods.Contains(contract.Method, StringComparer.OrdinalIgnoreCase)),
                string.Format(CultureInfo.InvariantCulture, "{0} {1} (module {2}) is declared but not mapped.", contract.Method, contract.Path, endpoint.Module));
        }
    }

    // ---- Q38: the link route is mapped from the identity module's contract ----------------------------------------------

    [Fact]
    public async Task Q38_the_invite_link_route_carries_the_contract_the_identity_module_declares()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var declared = Assert.Single(
            host.App.Services.GetRequiredService<ModuleCatalog>().Endpoints,
            e => e.Module == IdentityModule.ModuleName && e.Contract.Path == IdentityPaths.InvitationLink).Contract;
        IEndpointRouteBuilder routes = host.App;

        var route = Assert.Single(
            routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>(),
            e => string.Equals("/" + (e.RoutePattern.RawText ?? "").TrimStart('/'), IdentityPaths.InvitationLink, StringComparison.OrdinalIgnoreCase));

        Assert.Same(declared, route.Metadata.GetMetadata<EndpointContract>());
        Assert.Equal([declared.Method], route.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []);
    }
}
