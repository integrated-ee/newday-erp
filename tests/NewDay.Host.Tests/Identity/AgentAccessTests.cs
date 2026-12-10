using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec I4 and the identity part of M3 (slice 1, sections 2 and 7): an MCP client registered as an agent
/// principal connects with code + PKCE and a consent page, sees only the tools its scopes allow plus
/// simulate and explain, and every command it runs records the agent as actor and the person it acts for.
/// An agent's effective permission is its own set intersected with its owner's current permissions. Needs Docker.
/// </summary>
public sealed class AgentAccessTests(Postgres postgres) : IClassFixture<Postgres>
{
    /// <summary>What the MCP client asks for in spec I4: the accountant's scopes plus one the accountant lacks.</summary>
    private const string AgentScopes = "openid customer.write sales.post setup.admin";

    private static readonly string CustomerCreateInDemo = IdentityTestHost.CommandPath(DevTenant.DemoCompanyId, "customer.create");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task I4_the_agent_token_names_the_agent_principal_and_the_person_it_acts_for()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var token = await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes);
        var me = await host.MeAsync(token.RequireAccessToken());

        // The subject is the agent principal, not the person who connected it.
        Assert.Equal(ActorKind.Agent, me.Kind);
        Assert.Equal(DevTenant.McpAgentId.ToString("D"), me.Subject);
        Assert.Equal(DevTenant.AccountantPersonId.ToString("D"), me.OnBehalfOf);
        Assert.Equal(DevTenant.TenantId, me.Tenant);
        Assert.Equal(DevTenant.Slug, me.TenantSlug);
        Assert.Equal(DevTenant.McpClientId, me.ClientId);
        // Requested ∩ the agent's own commands ∩ the owner's: the accountant cannot hand out setup.admin.
        Assert.Contains(NewDayScopes.CustomerWrite, token.Scopes);
        Assert.Contains(NewDayScopes.SalesPost, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, me.Scopes);
    }

    [Fact]
    public async Task I4_the_agent_sees_only_the_tools_its_scopes_allow_plus_simulate_and_explain()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes);

        var tools = await host.VisibleToolsAsync(token.RequireAccessToken());

        // Not company.create (setup.admin), not identity.revoke-membership (identity.admin).
        Assert.Equal(["customer.create", "customer.update", "sales.post-invoice", MetaTools.Simulate, MetaTools.Explain], tools);
    }

    [Fact]
    public async Task Tool_visibility_follows_the_token_scopes_for_persons_too()
    {
        // [SCENARIO] Contrast for I4: the list must depend on the token. The admin with every scope sees every
        // command; the accountant with customer.write only sees the customer commands. Simulate and explain are
        // visible to every authenticated caller because they check the inner command per call.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = await host.SignInWebAsync(DevTenant.Admin, "openid customer.write sales.post setup.admin identity.admin");
        var accountant = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write");

        Assert.Equal(IdentityTestHost.AllTools, await host.VisibleToolsAsync(admin.RequireAccessToken()));
        Assert.Equal(
            ["customer.create", "customer.update", MetaTools.Simulate, MetaTools.Explain],
            await host.VisibleToolsAsync(accountant.RequireAccessToken()));
    }

    [Fact]
    public async Task M3_a_command_run_by_the_agent_records_the_agent_as_actor_acting_for_the_accountant()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes);

        using var response = await host.PostCommandAsync(CustomerCreateInDemo, token.RequireAccessToken());

        // The audit records both: the agent did it, for this person.
        var context = await IdentityTestHost.ReadContextAsync(response);
        Assert.Equal(DevTenant.TenantId, context.Tenant);
        Assert.Equal(DevTenant.DemoCompanyId, context.Company);
        Assert.Equal(DevTenant.McpAgentId.ToString("D"), context.ActorId);
        Assert.Equal(ActorKind.Agent, context.ActorKind);
        Assert.Equal(DevTenant.AccountantPersonId.ToString("D"), context.OnBehalfOfId);
        Assert.Equal(ActorKind.Person, context.OnBehalfOfKind);
    }

    [Fact]
    public async Task The_agent_cannot_reach_a_scope_its_owner_lacks_even_if_its_own_set_allows_everything()
    {
        // [SCENARIO] Effective permission = the agent's own set ∩ its owner's. With the agent's own set widened to
        // "*", the accountant's limits must still hold: no setup.admin, no identity.admin, company.create refused.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        await SetAgentCommandsAsync(host, ["*"]);

        var token = await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes + " identity.admin");

        Assert.DoesNotContain(NewDayScopes.SetupAdmin, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.IdentityAdmin, token.Scopes);
        using var response = await host.PostCommandAsync("/test/company.create", token.RequireAccessToken());
        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.MissingScope, error.Code);
        Assert.Equal(NewDayScopes.SetupAdmin, error.Rule);
    }

    [Fact]
    public async Task The_agent_gets_no_scope_beyond_its_own_commands_even_if_its_owner_has_it()
    {
        // [SCENARIO] The other half of the intersection: the accountant may post sales, but this agent was
        // registered for customer commands only, so it must not get sales.post or see sales tools.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        await SetAgentCommandsAsync(host, ["customer.*"]);

        var token = await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes);

        Assert.Contains(NewDayScopes.CustomerWrite, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.SalesPost, token.Scopes);
        Assert.Equal(
            ["customer.create", "customer.update", MetaTools.Simulate, MetaTools.Explain],
            await host.VisibleToolsAsync(token.RequireAccessToken()));
    }

    [Fact]
    public async Task The_agent_is_not_permitted_in_a_company_where_its_owner_has_no_role()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes);

        using var response = await host.PostCommandAsync(IdentityTestHost.CommandPath(Guid.NewGuid(), "customer.create"), token.RequireAccessToken());

        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.NotPermitted, error.Code);
    }

    [Fact]
    public async Task A_paused_agent_is_refused_with_its_existing_token()
    {
        // [SCENARIO] Pausing an agent must stop it now, not when its token expires.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        using (var before = await host.PostCommandAsync(CustomerCreateInDemo, token))
        {
            _ = await IdentityTestHost.ReadContextAsync(before);
        }

        await host.UpdateIdentityAsync(async db =>
        {
            var agent = await AgentAsync(db);
            agent.Active = false;
        });

        using var after = await host.PostCommandAsync(CustomerCreateInDemo, token);
        var error = await IdentityTestHost.ReadErrorAsync(after, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.NoMembership, error.Code);
    }

    [Fact]
    public async Task An_agent_is_refused_once_its_owner_loses_access()
    {
        // [SCENARIO] The intersection is with the owner's *current* permissions: suspending the accountant must also
        // stop the agent acting for them, with the token it already holds.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        using (var before = await host.PostCommandAsync(CustomerCreateInDemo, token))
        {
            _ = await IdentityTestHost.ReadContextAsync(before);
        }

        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<MembershipRecord> all = db.Memberships;
            var memberships = await all.Where(m => m.TenantId == DevTenant.TenantId && m.PersonId == DevTenant.AccountantPersonId).ToListAsync(Ct);
            Assert.NotEmpty(memberships);
            memberships.ForEach(m => m.Status = MembershipStatus.Suspended);
        });

        using var after = await host.PostCommandAsync(CustomerCreateInDemo, token);
        var error = await IdentityTestHost.ReadErrorAsync(after, HttpStatusCode.Forbidden);
        // The agent's access rests on its owner's membership; without it the agent has none either.
        Assert.Equal(AccessErrorCodes.NoMembership, error.Code);
    }

    [Fact]
    public async Task The_first_connection_asks_the_person_for_consent_and_deny_issues_no_code()
    {
        // [SCENARIO] The MCP client is not first-party: the person must see what the agent asks for and agree.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = new TestBrowser(host.Client);
        var request = IdentityTestHost.McpRequest(AgentScopes);

        var page = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Accountant, consent: null);

        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Null(page.Code);
        Assert.True(Html.IsConsentPage(page.Body), $"The MCP client's first authorization must show a consent page; got {page}");
        var fields = Html.HiddenInputs(page.Body);
        Assert.Equal(DevTenant.McpClientId, Html.Value(fields, "client_id"));
        Assert.False(string.IsNullOrEmpty(Html.Value(fields, OAuthFlow.AntiforgeryField)), "The consent form must carry an antiforgery token");

        var denied = await OAuthFlow.SubmitConsentAsync(browser, request, page.Body, "deny");

        Assert.Equal("access_denied", denied.Error);
        Assert.Equal(request.State, denied.State);
        Assert.Null(denied.Code);
    }

    [Fact]
    public async Task Consent_is_remembered_for_the_same_scopes()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = new TestBrowser(host.Client);
        var first = IdentityTestHost.McpRequest(AgentScopes);
        var accepted = await OAuthFlow.AuthorizeAsync(browser, first, DevTenant.Accountant, consent: "accept");
        Assert.NotNull(accepted.Code);

        var again = first with { State = "again-" + Guid.NewGuid().ToString("N"), Proof = Pkce.Create() };
        var second = await OAuthFlow.AuthorizeAsync(browser, again, signInAs: null, consent: null);

        Assert.True(second.Code is not null, $"After accepting once, the same request must get a code without the consent page; got {second}");
        Assert.Equal(again.State, second.State);
    }

    [Fact]
    public async Task Accepting_consent_without_the_antiforgery_token_issues_no_code()
    {
        // [SCENARIO] Otherwise another site could make a signed-in person "accept" an agent of the attacker's choosing.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var browser = new TestBrowser(host.Client);
        var request = IdentityTestHost.McpRequest(AgentScopes);
        var page = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Accountant, consent: null);
        Assert.True(Html.IsConsentPage(page.Body), $"Expected the consent page; got {page}");

        var outcome = await OAuthFlow.SubmitConsentAsync(browser, request, page.Body, "accept", withAntiforgery: false);

        Assert.Null(outcome.Code);
    }

    [Theory]
    [InlineData("http://127.0.0.1:43210/callback")]
    [InlineData("http://127.0.0.1:1234/callback")]
    [InlineData("http://localhost:51234/callback")]
    public async Task The_mcp_client_may_use_any_loopback_port(string loopbackRedirect)
    {
        // [SCENARIO] RFC 8252: a native client picks a free port at run time, so the registered loopback redirect
        // matches any port.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var request = IdentityTestHost.McpRequest(AgentScopes) with { RedirectUri = new Uri(loopbackRedirect) };

        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, DevTenant.Accountant, consent: "accept");

        Assert.True(outcome.Code is not null, $"A loopback redirect on any port must get a code; got {outcome}");
        var token = await OAuthFlow.RedeemCodeAsync(host.Client, request, outcome.Code!);
        Assert.Equal(HttpStatusCode.OK, token.Status);
    }

    [Theory]
    [InlineData("http://127.0.0.1:43210/elsewhere")]
    [InlineData("https://evil.example/callback")]
    public async Task The_mcp_client_gets_no_code_on_an_unregistered_redirect(string unregistered)
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var target = new Uri(unregistered);
        var request = IdentityTestHost.McpRequest(AgentScopes) with { RedirectUri = target };

        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, DevTenant.Accountant, consent: "accept");

        Assert.Null(outcome.Code);
        Assert.False(
            outcome.Location is not null && string.Equals(outcome.Location.GetLeftPart(UriPartial.Path), target.GetLeftPart(UriPartial.Path), StringComparison.OrdinalIgnoreCase),
            $"The server must not redirect to an unregistered URI; got {outcome}");
    }

    [Fact]
    public async Task The_mcp_client_may_send_the_resource_indicator_on_both_requests()
    {
        // [SCENARIO] The MCP authorization spec requires clients to send `resource` on the authorization *and* the
        // token request (RFC 8707); Claude does. Refusing it on the token request would break every MCP client.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var request = IdentityTestHost.McpRequest(AgentScopes);
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, DevTenant.Accountant, consent: "accept");
        var code = outcome.Code ?? throw new InvalidOperationException($"Expected a code; got {outcome}");

        var token = await OAuthFlow.RedeemCodeAsync(host.Client, request, code, resource: IdentityTestHost.McpResource);

        Assert.Equal(HttpStatusCode.OK, token.Status);
        var me = await host.MeAsync(token.RequireAccessToken());
        Assert.Equal(DevTenant.McpAgentId.ToString("D"), me.Subject);
    }

    [Fact]
    public async Task A_resource_indicator_for_another_server_gets_no_code()
    {
        // [SCENARIO] A token minted for some other resource server must not come from us (token audience confusion).
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var request = IdentityTestHost.McpRequest(AgentScopes) with { Resource = "https://other.example/mcp" };

        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, DevTenant.Accountant, consent: "accept");

        Assert.Null(outcome.Code);
    }

    [Fact]
    public async Task The_mcp_endpoint_publishes_protected_resource_metadata()
    {
        // [SCENARIO] RFC 9728: an MCP client that gets a 401 from /mcp finds our token service through this document.
        await using var host = await IdentityTestHost.StartAsync(postgres);

        using var response = await host.GetAsync(IdentityPaths.ProtectedResourceMetadata + "/mcp", accessToken: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var root = document.RootElement;

        Assert.Equal(IdentityTestHost.McpResource, root.GetProperty("resource").GetString());
        Assert.Equal(["http://localhost/"], Strings(root.GetProperty("authorization_servers")));
        Assert.Equal(["header"], Strings(root.GetProperty("bearer_methods_supported")));
        var scopes = Strings(root.GetProperty("scopes_supported"));
        Assert.Contains(NewDayScopes.SetupAdmin, scopes);
        Assert.Contains(NewDayScopes.CustomerWrite, scopes);
        Assert.Contains(NewDayScopes.SalesPost, scopes);
        Assert.Contains(NewDayScopes.IdentityAdmin, scopes);
    }

    private static async Task SetAgentCommandsAsync(IdentityTestHost host, List<string> commands) =>
        await host.UpdateIdentityAsync(async db =>
        {
            var agent = await AgentAsync(db);
            agent.Commands = commands;
        });

    private static Task<AgentPrincipalRecord> AgentAsync(IdentityDbContext db)
    {
        IQueryable<AgentPrincipalRecord> agents = db.AgentPrincipals;
        return agents.SingleAsync(a => a.Id == DevTenant.McpAgentId, Ct);
    }

    private static List<string> Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString() ?? "").ToList();
}
