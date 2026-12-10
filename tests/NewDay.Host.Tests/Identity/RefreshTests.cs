using System.Net;
using Microsoft.EntityFrameworkCore;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// A refresh token outlives many access tokens, so every refresh re-checks the principal as it is now:
/// membership, agent status and the permissions behind each scope. Otherwise a revoked person or paused
/// agent keeps minting fresh ten-minute tokens. Needs Docker.
/// </summary>
public sealed class RefreshTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string PersonScopes = "openid offline_access customer.write sales.post";
    private const string AgentScopes = "openid offline_access customer.write sales.post";

    private static readonly string[] CatalogScopes =
        [NewDayScopes.SetupAdmin, NewDayScopes.CustomerWrite, NewDayScopes.SalesPost, NewDayScopes.IdentityAdmin];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_refresh_after_the_membership_is_suspended_is_refused_invalid_grant()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, PersonScopes);
        var refreshToken = RefreshTokenOf(token);

        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<MembershipRecord> all = db.Memberships;
            var memberships = await all.Where(m => m.TenantId == DevTenant.TenantId && m.PersonId == DevTenant.AccountantPersonId).ToListAsync(Ct);
            Assert.NotEmpty(memberships);
            memberships.ForEach(m => m.Status = MembershipStatus.Suspended);
        });

        var refreshed = await OAuthFlow.RefreshAsync(host.Client, DevTenant.WebClientId, refreshToken);

        Assert.Equal(HttpStatusCode.BadRequest, refreshed.Status);
        Assert.Equal("invalid_grant", refreshed.Error);
        Assert.Null(refreshed.AccessToken);
    }

    [Fact]
    public async Task An_agent_refresh_returns_a_new_token_for_the_agent_acting_for_its_owner()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes);

        var refreshed = await OAuthFlow.RefreshAsync(host.Client, DevTenant.McpClientId, RefreshTokenOf(token));

        Assert.Equal(HttpStatusCode.OK, refreshed.Status);
        Assert.InRange(refreshed.ExpiresIn ?? 0L, 1L, 600L);
        var me = await host.MeAsync(refreshed.RequireAccessToken());
        Assert.Equal(ActorKind.Agent, me.Kind);
        Assert.Equal(DevTenant.McpAgentId.ToString("D"), me.Subject);
        Assert.Equal(DevTenant.AccountantPersonId.ToString("D"), me.OnBehalfOf);
    }

    [Fact]
    public async Task A_refresh_after_the_agent_is_paused_is_refused_invalid_grant()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes);
        var refreshToken = RefreshTokenOf(token);

        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<AgentPrincipalRecord> agents = db.AgentPrincipals;
            var agent = await agents.SingleAsync(a => a.Id == DevTenant.McpAgentId, Ct);
            agent.Active = false;
        });

        var refreshed = await OAuthFlow.RefreshAsync(host.Client, DevTenant.McpClientId, refreshToken);

        Assert.Equal(HttpStatusCode.BadRequest, refreshed.Status);
        Assert.Equal("invalid_grant", refreshed.Error);
        Assert.Null(refreshed.AccessToken);
    }

    [Fact]
    public async Task A_refresh_drops_a_scope_the_roles_no_longer_allow()
    {
        // [SCENARIO] Taking sales posting away from the Bookkeeping permission set must take sales.post out of the
        // next token, not leave it in every refreshed token until the person signs in again. contract.* goes too, because
        // contract.run-billing and contract.bill-period need sales.post (spec contracts C38) and would keep it.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, PersonScopes);
        Assert.Contains(NewDayScopes.SalesPost, token.Scopes);

        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<PermissionSetRecord> sets = db.PermissionSets;
            var bookkeeping = await sets.SingleAsync(p => p.TenantId == DevTenant.TenantId && p.Name == "Bookkeeping", Ct);
            Assert.Contains("sales.*", bookkeeping.Commands);
            bookkeeping.Commands = bookkeeping.Commands.Where(c => c is not "sales.*" and not "contract.*").ToList();
        });

        var refreshed = await OAuthFlow.RefreshAsync(host.Client, DevTenant.WebClientId, RefreshTokenOf(token));

        Assert.Equal(HttpStatusCode.OK, refreshed.Status);
        Assert.Contains(NewDayScopes.CustomerWrite, refreshed.Scopes);
        Assert.DoesNotContain(NewDayScopes.SalesPost, refreshed.Scopes);
        Assert.DoesNotContain("sales.post-invoice", await host.VisibleToolsAsync(refreshed.RequireAccessToken()));
    }

    [Fact]
    public async Task A_refresh_may_ask_for_fewer_scopes_and_gets_only_those()
    {
        // [SCENARIO] RFC 6749 6: a client may narrow a refresh to what it needs right now (least privilege).
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, PersonScopes);

        var refreshed = await OAuthFlow.RefreshAsync(host.Client, DevTenant.WebClientId, RefreshTokenOf(token), scope: NewDayScopes.CustomerWrite);

        Assert.Equal(HttpStatusCode.OK, refreshed.Status);
        Assert.Equal([NewDayScopes.CustomerWrite], refreshed.Scopes.Intersect(CatalogScopes, StringComparer.Ordinal).ToList());
        var me = await host.MeAsync(refreshed.RequireAccessToken());
        Assert.Equal([NewDayScopes.CustomerWrite], me.Scopes.Intersect(CatalogScopes, StringComparer.Ordinal).ToList());
    }

    private static string RefreshTokenOf(TokenResult token) =>
        token.RefreshToken ?? throw new InvalidOperationException($"offline_access must yield a refresh token: {token.Body}");
}
