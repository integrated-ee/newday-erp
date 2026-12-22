using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Identity commands on the real host (docs/specs/slice-2/identity.md, sections 4 and 5): an admin changes
/// memberships over REST, the change takes effect on the next call of the person concerned, the token
/// service's own command is closed to REST and MCP, and the people list is served. Needs Docker.
/// </summary>
public sealed class IdentitySurfaceTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminScopes = "openid identity.admin";
    private const string AccountantScopes = "openid offline_access customer.write sales.post";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonObject Revoke(Guid person) => new() { ["commandId"] = Guid.NewGuid(), ["personId"] = person };

    private static async Task<HttpResponseMessage> PostAsync(IdentityTestHost host, string token, string command, JsonObject body, bool simulate = false) =>
        await host.PostCommandAsync("/commands/" + command + (simulate ? "/simulate" : ""), token, body: body.ToJsonString());

    private static async Task<CommandResult> ExecuteAsync(IdentityTestHost host, string token, string command, JsonObject body)
    {
        using var response = await PostAsync(host, token, command, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"POST /commands/{command} must execute (200); got {response.StatusCode}: {text}");
        var result = System.Text.Json.JsonSerializer.Deserialize<CommandResult>(text, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.");
        Assert.True(result.Committed && result.Succeeded, $"{command} must commit; got {text}");
        return result;
    }

    [Fact]
    public async Task I26_a_revoked_member_loses_access_on_the_next_call_refresh_and_sign_in_and_so_do_their_agents()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var accountant = await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes);
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, "openid customer.write sales.post")).RequireAccessToken();
        Assert.Equal(DevTenant.AccountantPersonId.ToString("D"), (await host.MeAsync(accountant.RequireAccessToken())).Subject);

        await ExecuteAsync(host, admin, "identity.revoke-membership", Revoke(DevTenant.AccountantPersonId));

        using (var me = await host.GetAsync(IdentityPaths.Me, accountant.RequireAccessToken()))
        {
            Assert.Equal(AccessErrorCodes.NoMembership, (await IdentityTestHost.ReadErrorAsync(me, HttpStatusCode.Forbidden)).Code);
        }

        using (var me = await host.GetAsync(IdentityPaths.Me, agent))
        {
            Assert.Equal(AccessErrorCodes.NoMembership, (await IdentityTestHost.ReadErrorAsync(me, HttpStatusCode.Forbidden)).Code);
        }

        var refreshed = await OAuthFlow.RefreshAsync(host.Client, DevTenant.WebClientId, accountant.RefreshToken ?? throw new InvalidOperationException("offline_access must give a refresh token"));
        Assert.Equal("invalid_grant", refreshed.Error);
        Assert.Null(refreshed.AccessToken);

        var again = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), IdentityTestHost.WebRequest(AccountantScopes), DevTenant.Accountant);
        Assert.Null(again.Code);
        Assert.Equal("access_denied", again.Error);

        // The admin is untouched.
        Assert.Equal(DevTenant.AdminPersonId.ToString("D"), (await host.MeAsync(admin)).Subject);
    }

    [Fact]
    public async Task I27_a_removed_role_stops_granting_its_companies_and_scopes_at_once()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var accountant = await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes);
        Assert.Equal([DevTenant.DemoCompanyId], (await host.MeAsync(accountant.RequireAccessToken())).Companies);

        await ExecuteAsync(host, admin, "identity.remove-role", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["personId"] = DevTenant.AccountantPersonId,
            ["role"] = "Accountant",
        });

        var me = await host.MeAsync(accountant.RequireAccessToken());
        Assert.Empty(me.Companies);
        Assert.False(me.AllCompanies);
        var refreshed = await OAuthFlow.RefreshAsync(host.Client, DevTenant.WebClientId, accountant.RefreshToken!);
        Assert.Equal(HttpStatusCode.OK, refreshed.Status);
        Assert.DoesNotContain(NewDayScopes.CustomerWrite, refreshed.Scopes);
        Assert.DoesNotContain(NewDayScopes.SalesPost, refreshed.Scopes);
    }

    [Fact]
    public async Task I22_an_assigned_role_widens_what_the_next_sign_in_grants()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var before = await host.SignInWebAsync(DevTenant.Accountant, "openid setup.admin customer.write");
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, before.Scopes);

        await ExecuteAsync(host, admin, "identity.assign-role", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["personId"] = DevTenant.AccountantPersonId,
            ["role"] = "Admin",
        });

        var after = await host.SignInWebAsync(DevTenant.Accountant, "openid setup.admin customer.write");
        Assert.Contains(NewDayScopes.SetupAdmin, after.Scopes);
        Assert.True((await host.MeAsync(after.RequireAccessToken())).AllCompanies, "Admin for every company is tenant-wide");
    }

    [Fact]
    public async Task I29_the_token_services_acceptance_command_is_closed_to_REST_and_MCP_even_for_an_admin()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var accept = new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["invitationId"] = Guid.NewGuid(),
            ["personId"] = Guid.NewGuid(),
            ["issuer"] = "https://login.microsoftonline.com/5b1f0f0e-1111-4c4c-9d9d-0123456789ab/v2.0",
            ["subject"] = "8e0c2f6e-2222-4a4a-8b8b-0123456789ab",
            ["email"] = "someone@example.com",
            ["emailVerified"] = true,
            ["acceptedOn"] = "2026-11-10",
        };

        using (var response = await PostAsync(host, admin, "identity.accept-invitation", accept))
        {
            Assert.Equal(AccessErrorCodes.InternalCommand, (await EntraHost.ErrorAsync(response, HttpStatusCode.Forbidden)).Code);
        }

        using (var response = await PostAsync(host, admin, "identity.accept-invitation", accept, simulate: true))
        {
            Assert.Equal(AccessErrorCodes.InternalCommand, (await EntraHost.ErrorAsync(response, HttpStatusCode.Forbidden)).Code);
        }

        await using var mcp = await ConnectMcpAsync(host, admin);
        var tools = (await mcp.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).ToArray();
        Assert.Contains("identity_invite_person", tools);
        Assert.Contains("identity_revoke_membership", tools);
        Assert.DoesNotContain("identity_accept_invitation", tools);
    }

    [Fact]
    public async Task I30_an_admin_invites_over_REST_and_a_person_without_identity_admin_is_refused_the_scope()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var invitation = Guid.NewGuid();
        JsonObject Invite() => new()
        {
            ["commandId"] = Guid.NewGuid(),
            ["invitationId"] = invitation,
            ["email"] = "new.person@example.com",
            ["expiresOn"] = EntraHost.Today.AddDays(7).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["roles"] = new JsonArray(new JsonObject { ["role"] = "Accountant", ["companies"] = new JsonArray(DevTenant.DemoCompanyId.ToString("D")) }),
        };

        using (var refused = await PostAsync(host, accountant, "identity.invite-person", Invite()))
        {
            var error = await EntraHost.ErrorAsync(refused, HttpStatusCode.Forbidden);
            Assert.Equal(AccessErrorCodes.MissingScope, error.Code);
            Assert.Equal(NewDayScopes.IdentityAdmin, error.Rule);
        }

        await ExecuteAsync(host, admin, "identity.invite-person", Invite());

        var store = Assert.IsAssignableFrom<IStateStore>(host.App.Services.GetService(typeof(IKernel)));
        var state = Assert.IsType<InvitationState>((await store.GetStateAsync(new TenantId(DevTenant.TenantId), IdentityStreams.Invitation(invitation), Ct))?.State);
        Assert.Equal(InvitationStatus.Pending, state.Status);
        Assert.Equal("new.person@example.com", state.Email);
    }

    [Fact]
    public async Task I31_the_people_list_shows_members_and_pending_invitations_with_status_and_roles()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await ExecuteAsync(host, admin, "identity.invite-person", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["invitationId"] = Guid.NewGuid(),
            ["email"] = "invitee@example.com",
            ["expiresOn"] = EntraHost.Today.AddDays(7).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["roles"] = new JsonArray(new JsonObject { ["role"] = "Accountant" }),
            ["displayName"] = "In Vitee",
        });

        var rows = ReadSurface.Arr(await ReadSurface.OkAsync(host, "/queries/" + IdentityReadNames.People, admin, ReadSurface.DemoId));

        var adminRow = ReadSurface.Find(rows, "email", DevTenant.Admin);
        Assert.Equal(("Dev Admin", "active", "Admin"), (ReadSurface.Str(adminRow["name"]), ReadSurface.Str(adminRow["status"]), ReadSurface.Str(adminRow["roles"])));
        var accountantRow = ReadSurface.Find(rows, "email", DevTenant.Accountant);
        Assert.Equal(("Dev Accountant", "active", "Accountant"), (ReadSurface.Str(accountantRow["name"]), ReadSurface.Str(accountantRow["status"]), ReadSurface.Str(accountantRow["roles"])));
        var invitee = ReadSurface.Find(rows, "email", "invitee@example.com");
        Assert.Equal(("In Vitee", "invited", "Accountant"), (ReadSurface.Str(invitee["name"]), ReadSurface.Str(invitee["status"]), ReadSurface.Str(invitee["roles"])));

        var views = ReadSurface.Arr(await ReadSurface.OkAsync(host, ReadPaths.Views, admin));
        var people = ReadSurface.Find(views, "id", IdentityReadNames.People);
        Assert.Equal(("grid", IdentityReadNames.People), (ReadSurface.Str(people["kind"]), ReadSurface.Str(people["query"])));
    }

    private static async Task<McpClient> ConnectMcpAsync(IdentityTestHost host, string accessToken)
    {
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        try
        {
            return await McpClient.CreateAsync(transport, McpTestOptions.Client(), null, Ct);
        }
        catch
        {
            await transport.DisposeAsync();
            throw;
        }
    }
}
