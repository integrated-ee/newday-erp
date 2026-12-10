using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/planning.md MRP83, MRP89 and planning-extensions PX37 on the real host (PostgreSQL kernel, the shipped
/// distribution): the scopes <c>planning.propose</c> (save, discard) and <c>planning.approve</c> (accept) decide what
/// <c>/me/commands</c> offers, so the set record's <i>Accept</i> is offered only to a caller who may accept; a token with
/// <c>planning.propose</c> only is refused <c>planning.accept-proposals</c> by the gateway (403) before any handler runs.
/// G-APP's <c>acme-aps</c> is not in the dev seed, so an agent token with <c>planning.propose</c> only stands for it
/// (erratum PXE25). Needs Docker.
/// </summary>
public sealed class PlanningP3HostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Save = "planning.save-proposals";
    private const string Accept = "planning.accept-proposals";
    private const string Discard = "planning.discard-proposals";

    private async Task<IdentityTestHost> StartAsync() =>
        await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: global::NewDay.Server.Distribution.Modules());

    private static async Task<string[]> MyCommandsAsync(IdentityTestHost host, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReadPaths.MyCommands);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return [.. JsonNode.Parse(text)!["commands"]!.AsArray().Select(n => (string)n!)];
    }

    [Fact]
    public void The_scope_catalog_maps_save_and_discard_to_propose_and_accept_to_approve()
    {
        // [SCENARIO] Proposal sets: save-proposals and discard-proposals need planning.propose, accept-proposals planning.approve.
        Assert.Equal("planning.propose", ScopeCatalog.Default.ScopeFor(Save));
        Assert.Equal("planning.propose", ScopeCatalog.Default.ScopeFor(Discard));
        Assert.Equal("planning.approve", ScopeCatalog.Default.ScopeFor(Accept));
    }

    [Fact]
    public async Task MRP83_the_admin_is_offered_Accept_and_Discard_and_an_agent_with_planning_propose_only_is_not_offered_Accept()
    {
        // [SCENARIO] MRP83
        await using var host = await StartAsync();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, "openid setup.admin planning.propose planning.approve")).RequireAccessToken();
        var agent = (await host.SignInMcpAsync(DevTenant.Admin, "openid planning.propose")).RequireAccessToken();

        var adminCommands = await MyCommandsAsync(host, admin);
        var agentCommands = await MyCommandsAsync(host, agent);

        Assert.Contains(Accept, adminCommands);
        Assert.Contains(Discard, adminCommands);
        Assert.Contains(Save, agentCommands);
        Assert.Contains(Discard, agentCommands);
        Assert.DoesNotContain(Accept, agentCommands);
    }

    [Fact]
    public async Task PX37_a_token_with_planning_propose_only_is_refused_accept_proposals_with_403_by_the_gateway()
    {
        // [SCENARIO] PX37. The gateway answers before the handler, so the set need not exist. The spec names
        // auth.not-permitted; a token that cannot hold planning.approve gets the scope check's auth.missing-scope (DD73).
        // Either is the gateway's 403 (erratum PXE25).
        await using var host = await StartAsync();
        var agent = (await host.SignInMcpAsync(DevTenant.Admin, "openid planning.propose")).RequireAccessToken();
        var body = new JsonObject { ["commandId"] = Guid.NewGuid(), ["setId"] = "X1", ["provenance"] = new JsonObject { ["reason"] = "PX37" } };

        using var response = await host.PostCommandAsync("/commands/" + Accept, agent, DemoId, body.ToJsonString());

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{(int)response.StatusCode}: {text}");
        var code = (string?)(JsonNode.Parse(text)?["errors"] as JsonArray)?[0]?["code"];
        Assert.Contains(code, new[] { AccessErrorCodes.NotPermitted, AccessErrorCodes.MissingScope });
    }

    [Fact]
    public async Task MRP89_the_accountant_is_not_offered_accept_or_the_planning_setup_commands()
    {
        // [SCENARIO] MRP89: Bookkeeping reads the plan; planning.accept-proposals and the setup commands are not granted.
        await using var host = await StartAsync();
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write sales.post")).RequireAccessToken();

        var admin = (await host.SignInWebAsync(DevTenant.Admin, "openid setup.admin planning.propose planning.approve planning.setup")).RequireAccessToken();

        var commands = await MyCommandsAsync(host, accountant);

        // The admin is offered what the accountant is not (so the comparison is not vacuous).
        Assert.Contains(Accept, await MyCommandsAsync(host, admin));
        Assert.DoesNotContain(Accept, commands);
        Assert.DoesNotContain("planning.set-item-parameters", commands);
        Assert.DoesNotContain("planning.set-cut-pattern", commands);
    }
}
